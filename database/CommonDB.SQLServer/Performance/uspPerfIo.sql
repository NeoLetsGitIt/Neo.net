-- [Performance] 04 디스크 I/O
--   "디스크가 느린가, 아니면 불필요하게 많이 읽는가" 를 가른다.
--   [수집]  A~E   : 파일별 지연 / DB별 집계 / 대기 중 I/O / I/O 대기유형 / 처리량 카운터
--   [DRILL] D1~D5 : 물리읽기 상위 / 논리읽기 상위 / 현재 I/O 대기 세션 / 인덱스별 I/O 래치 / 로그 쓰기
--   판독 기준 (avg_read_stall_ms / avg_write_stall_ms)
--     데이터 파일 : 읽기 < 10ms, 쓰기 < 10ms (NVMe < 3ms)
--     로그 파일   : 쓰기 < 5ms - 커밋이 잦은 워크로드는 여기가 제일 중요 (WRITELOG)
CREATE PROCEDURE [dbo].[uspPerfIo]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB). [E]/[D4] 대상
	@Section		NVARCHAR(200)	= NULL		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
AS
BEGIN
	SET NOCOUNT, XACT_ABORT ON;
	SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

	--################################################
	DECLARE @INIT_TRANCOUNT			INT = @@TRANCOUNT,
	-- Declare Common Error Variable
			@ERROR_SQL_SUCCESS		INT = 0,
			@ERROR_SQL_EXCEPTION	INT = 1,
			@ERROR_INVALID_PARAM	INT = 2;
	--################################################

	SET @DatabaseName = ISNULL(@DatabaseName, DB_NAME());
	DECLARE @DbId INT = DB_ID(@DatabaseName);
	IF @DbId IS NULL
	BEGIN
		RAISERROR(N'점검 대상 DB 가 없습니다: %s', 16, 1, @DatabaseName);
		RETURN @ERROR_INVALID_PARAM;
	END

	DECLARE @ExecInDB NVARCHAR(300) = QUOTENAME(@DatabaseName) + N'.sys.sp_executesql',
			@Sql		NVARCHAR(MAX);

	BEGIN TRY
		PRINT N'===== [04] 디스크 I/O / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 파일별 I/O 지연 (인스턴스 시작 이후 누적)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 파일별 I/O 지연 ===';
			SELECT	[section]			= N'A',
					db_name				= DB_NAME(vfs.database_id),
					file_type			= mf.type_desc,
					logical_name		= mf.name,
					mf.physical_name,
					size_gb				= CAST(vfs.size_on_disk_bytes / 1073741824.0 AS DECIMAL(10,2)),
					reads				= vfs.num_of_reads,
					writes				= vfs.num_of_writes,
					read_gb				= CAST(vfs.num_of_bytes_read / 1073741824.0 AS DECIMAL(12,2)),
					written_gb			= CAST(vfs.num_of_bytes_written / 1073741824.0 AS DECIMAL(12,2)),
					avg_read_stall_ms	= CAST(1.0 * vfs.io_stall_read_ms / NULLIF(vfs.num_of_reads, 0) AS DECIMAL(10,2)),
					avg_write_stall_ms	= CAST(1.0 * vfs.io_stall_write_ms / NULLIF(vfs.num_of_writes, 0) AS DECIMAL(10,2)),
					avg_stall_ms		= CAST(1.0 * vfs.io_stall / NULLIF(vfs.num_of_reads + vfs.num_of_writes, 0) AS DECIMAL(10,2)),
					verdict				= CASE
											  WHEN mf.type_desc = N'LOG'
												   AND 1.0 * vfs.io_stall_write_ms / NULLIF(vfs.num_of_writes, 0) > 5
												   THEN N'!! 로그 쓰기 지연 > 5ms - 커밋 지연 직결'
											  WHEN mf.type_desc = N'ROWS'
												   AND 1.0 * vfs.io_stall_read_ms / NULLIF(vfs.num_of_reads, 0) > 20
												   THEN N'!! 데이터 읽기 지연 > 20ms'
											  WHEN mf.type_desc = N'ROWS'
												   AND 1.0 * vfs.io_stall_write_ms / NULLIF(vfs.num_of_writes, 0) > 20
												   THEN N'!! 데이터 쓰기 지연 > 20ms'
											  ELSE N'OK' END
			FROM	sys.dm_io_virtual_file_stats(NULL, NULL) AS vfs
			JOIN	sys.master_files AS mf ON mf.database_id = vfs.database_id AND mf.file_id = vfs.file_id
			ORDER BY vfs.io_stall DESC;
		END

		/*==========================================================================================
		  [B] DB별 I/O 집계 - 어느 DB 가 스토리지를 점유하는지
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] DB별 I/O 점유 ===';
			SELECT	[section]	= N'B',
					db_name		= DB_NAME(vfs.database_id),
					total_io	= SUM(vfs.num_of_reads + vfs.num_of_writes),
					io_pct		= CAST(100.0 * SUM(vfs.num_of_reads + vfs.num_of_writes)
									   / NULLIF(SUM(SUM(vfs.num_of_reads + vfs.num_of_writes)) OVER (), 0) AS DECIMAL(5,2)),
					stall_sec	= CAST(SUM(vfs.io_stall) / 1000.0 AS DECIMAL(18,1)),
					stall_pct	= CAST(100.0 * SUM(vfs.io_stall) / NULLIF(SUM(SUM(vfs.io_stall)) OVER (), 0) AS DECIMAL(5,2)),
					read_gb		= CAST(SUM(vfs.num_of_bytes_read) / 1073741824.0 AS DECIMAL(12,2)),
					written_gb	= CAST(SUM(vfs.num_of_bytes_written) / 1073741824.0 AS DECIMAL(12,2))
			FROM	sys.dm_io_virtual_file_stats(NULL, NULL) AS vfs
			GROUP BY vfs.database_id
			ORDER BY SUM(vfs.io_stall) DESC;
		END

		/*==========================================================================================
		  [C] 지금 처리 중인(완료 대기) I/O 요청 - 순간 스냅샷
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] 대기 중 I/O 요청 ===';
			SELECT	[section]	= N'C',
					pending_ms	= pio.io_pending_ms_ticks,
					is_pending	= pio.io_pending,
					db_name		= DB_NAME(vfs.database_id),
					file_name	= mf.name,
					mf.type_desc,
					pio.io_type,
					pio.scheduler_address
			FROM	sys.dm_io_pending_io_requests AS pio
			JOIN	sys.dm_io_virtual_file_stats(NULL, NULL) AS vfs ON vfs.file_handle = pio.io_handle
			JOIN	sys.master_files AS mf ON mf.database_id = vfs.database_id AND mf.file_id = vfs.file_id
			ORDER BY pio.io_pending_ms_ticks DESC;
		END

		/*==========================================================================================
		  [D] I/O 관련 대기 누적
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] I/O 관련 대기 ===';
			SELECT	[section]	= N'D',
					ws.wait_type,
					ws.waiting_tasks_count,
					wait_sec	= CAST(ws.wait_time_ms / 1000.0 AS DECIMAL(18,1)),
					avg_wait_ms	= CAST(1.0 * ws.wait_time_ms / NULLIF(ws.waiting_tasks_count, 0) AS DECIMAL(18,2)),
					max_wait_ms	= ws.max_wait_time_ms,
					meaning		= CASE ws.wait_type
									  WHEN N'PAGEIOLATCH_SH'		THEN N'읽을 페이지를 디스크에서 가져오는 중 (버퍼 미스)'
									  WHEN N'PAGEIOLATCH_EX'		THEN N'쓸 페이지를 디스크에서 가져오는 중'
									  WHEN N'PAGEIOLATCH_UP'		THEN N'갱신 대상 페이지 읽기 대기'
									  WHEN N'WRITELOG'				THEN N'트랜잭션 로그 flush 대기 - 커밋 지연의 주범'
									  WHEN N'LOGBUFFER'				THEN N'로그 버퍼 확보 대기 - 커밋 폭주 신호'
									  WHEN N'IO_COMPLETION'			THEN N'비데이터 페이지 I/O (정렬 spill 등)'
									  WHEN N'ASYNC_IO_COMPLETION'	THEN N'비동기 I/O 완료 대기 (백업/파일증가 등)'
									  WHEN N'BACKUPIO'				THEN N'백업 I/O - 백업 창과 피크가 겹치는지 확인'
									  ELSE N'' END
			FROM	sys.dm_os_wait_stats AS ws
			WHERE	ws.wait_type IN (N'PAGEIOLATCH_SH', N'PAGEIOLATCH_EX', N'PAGEIOLATCH_UP',
									 N'WRITELOG', N'LOGBUFFER', N'IO_COMPLETION',
									 N'ASYNC_IO_COMPLETION', N'BACKUPIO', N'BACKUPBUFFER')
			ORDER BY ws.wait_time_ms DESC;
		END

		/*==========================================================================================
		  [E] I/O 처리량 카운터 (누적) - 구간 비율은 uspPerfSnapshotDelta 로 계산
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] I/O 관련 성능 카운터 ===';
			SELECT	[section]		= N'E',
					object_name		= RTRIM(object_name),
					counter_name	= RTRIM(counter_name),
					instance		= RTRIM(instance_name),
					cntr_value
			FROM	sys.dm_os_performance_counters
			WHERE	counter_name IN (N'Page reads/sec', N'Page writes/sec', N'Readahead pages/sec',
									 N'Checkpoint pages/sec', N'Log Flushes/sec', N'Log Flush Wait Time',
									 N'Log Flush Waits/sec', N'Log Bytes Flushed/sec')
			AND		(RTRIM(instance_name) IN (N'', N'_Total') OR RTRIM(instance_name) = @DatabaseName)
			ORDER BY object_name, counter_name;
		END

		/*==========================================================================================
		  [D1] 물리 읽기 상위 쿼리 - 실제로 디스크를 때리는 문장
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			PRINT N'=== [D1] DRILL: 물리 읽기 상위 20 쿼리 ===';
			SELECT TOP (20)
					[section]			= N'D1',
					proc_name			= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					db_name				= DB_NAME(st.dbid),
					qs.execution_count,
					total_phys_reads	= qs.total_physical_reads,
					avg_phys_reads		= qs.total_physical_reads / NULLIF(qs.execution_count, 0),
					total_logical_rd	= qs.total_logical_reads,
					avg_logical_rd		= qs.total_logical_reads / NULLIF(qs.execution_count, 0),
					avg_elapsed_ms		= CAST(qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,2)),
					qs.last_execution_time,
					stmt				= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
											  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
													ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			WHERE	qs.total_physical_reads > 0
			ORDER BY qs.total_physical_reads DESC;
		END

		/*==========================================================================================
		  [D2] 논리 읽기 상위 쿼리 - "호출당 논리읽기 × 호출 수" 가 큰 것이 고빈도 OLTP 의 진짜 문제
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 논리 읽기 상위 20 쿼리 ===';
			SELECT TOP (20)
					[section]			= N'D2',
					proc_name			= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					db_name				= DB_NAME(st.dbid),
					qs.execution_count,
					total_logical_rd	= qs.total_logical_reads,
					avg_logical_rd		= qs.total_logical_reads / NULLIF(qs.execution_count, 0),
					avg_rows			= qs.total_rows / NULLIF(qs.execution_count, 0),
					reads_per_row		= CAST(1.0 * qs.total_logical_reads / NULLIF(qs.total_rows, 0) AS DECIMAL(18,2)),
					avg_elapsed_ms		= CAST(qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,2)),
					logical_rd_pct		= CAST(100.0 * qs.total_logical_reads / NULLIF(SUM(qs.total_logical_reads) OVER (), 0) AS DECIMAL(5,2)),
					stmt				= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
											  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
													ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			ORDER BY qs.total_logical_reads DESC;
		END

		/*==========================================================================================
		  [D3] 지금 I/O 를 기다리는 세션 - 어떤 문장이 어떤 파일을 기다리는지
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: 현재 I/O 대기 세션 ===';
			SELECT	[section]	= N'D3',
					wt.session_id,
					wt.wait_type,
					wait_ms		= wt.wait_duration_ms,
					wt.resource_description,
					proc_name	= OBJECT_NAME(st.objectid, st.dbid),
					r.command, r.status,
					r.reads, r.writes, r.logical_reads,
					host		= s.host_name,
					program		= s.program_name,
					stmt		= SUBSTRING(st.text, r.statement_start_offset / 2 + 1,
									  (CASE WHEN r.statement_end_offset = -1 THEN DATALENGTH(st.text)
											ELSE r.statement_end_offset END - r.statement_start_offset) / 2 + 1)
			FROM	sys.dm_os_waiting_tasks AS wt
			JOIN	sys.dm_exec_requests AS r ON r.session_id = wt.session_id
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = wt.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	wt.wait_type LIKE N'PAGEIOLATCH%'
			OR		wt.wait_type IN (N'WRITELOG', N'LOGBUFFER', N'IO_COMPLETION', N'ASYNC_IO_COMPLETION')
			ORDER BY wt.wait_duration_ms DESC;
		END

		/*==========================================================================================
		  [D4] 인덱스별 I/O 래치 대기 - 대상 DB. 캐시에 없는 페이지를 자주 읽는 인덱스
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 인덱스별 I/O 래치 대기 (상위 20) ===';
			SET @Sql = N'
			SELECT TOP (20)
					[section]			= N''D4'',
					table_name			= OBJECT_NAME(os.object_id),
					index_name			= ISNULL(i.name, N''(heap)''),
					i.type_desc,
					os.range_scan_count,
					os.singleton_lookup_count,
					page_io_latch_cnt	= os.page_io_latch_wait_count,
					page_io_latch_ms	= os.page_io_latch_wait_in_ms,
					avg_io_latch_ms		= CAST(1.0 * os.page_io_latch_wait_in_ms / NULLIF(os.page_io_latch_wait_count, 0) AS DECIMAL(10,2)),
					page_latch_ms		= os.page_latch_wait_in_ms,
					leaf_inserts		= os.leaf_insert_count,
					leaf_deletes		= os.leaf_delete_count,
					page_splits			= os.leaf_allocation_count
			FROM	sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
			JOIN	sys.indexes AS i ON i.object_id = os.object_id AND i.index_id = os.index_id
			WHERE	OBJECTPROPERTY(os.object_id, ''IsUserTable'') = 1
			AND		os.page_io_latch_wait_in_ms > 0
			ORDER BY os.page_io_latch_wait_in_ms DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [D5] DB별 로그 쓰기 지연 - WRITELOG 대기가 상위면 uspPerfTransactionLog 로 넘어간다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: DB별 로그 쓰기 지연 ===';
			SELECT	[section]			= N'D5',
					db_name				= DB_NAME(vfs.database_id),
					log_writes			= vfs.num_of_writes,
					log_written_gb		= CAST(vfs.num_of_bytes_written / 1073741824.0 AS DECIMAL(12,2)),
					avg_write_stall_ms	= CAST(1.0 * vfs.io_stall_write_ms / NULLIF(vfs.num_of_writes, 0) AS DECIMAL(10,3)),
					avg_write_kb		= CAST(1.0 * vfs.num_of_bytes_written / NULLIF(vfs.num_of_writes, 0) / 1024 AS DECIMAL(10,2)),
					note				= CASE WHEN 1.0 * vfs.io_stall_write_ms / NULLIF(vfs.num_of_writes, 0) > 5
											   THEN N'!! 커밋 지연 발생 중 - uspPerfTransactionLog 확인' ELSE N'OK' END
			FROM	sys.dm_io_virtual_file_stats(NULL, NULL) AS vfs
			JOIN	sys.master_files AS mf ON mf.database_id = vfs.database_id AND mf.file_id = vfs.file_id
			WHERE	mf.type_desc = N'LOG'
			ORDER BY vfs.io_stall_write_ms DESC;
		END

		RETURN @ERROR_SQL_SUCCESS;
	END TRY
	BEGIN CATCH
		DECLARE
			@ERROR_NUMBER		INT				= ERROR_NUMBER(),
			@ERROR_SEVERITY		INT				= ERROR_SEVERITY(),
			@ERROR_STATE		INT				= ERROR_STATE(),
			@ERROR_PROCEDURE	NVARCHAR(128)	= ERROR_PROCEDURE(),
			@ERROR_LINE			INT				= ERROR_LINE(),
			@ERROR_MESSAGE		NVARCHAR(2048)	= ERROR_MESSAGE(),
			@CALLER				NVARCHAR(MAX)	= OBJECT_NAME(@@PROCID);

		EXEC	dbo.uspLogErrorHandle
					@ERROR_NUMBER,
					@ERROR_SEVERITY,
					@ERROR_STATE,
					@ERROR_PROCEDURE,
					@ERROR_LINE,
					@ERROR_MESSAGE,
					@CALLER

		RETURN @ERROR_SQL_EXCEPTION;
	END CATCH
END
GO

/* TEST CODE
EXEC dbo.uspPerfIo N'AdventureWorks2017'
EXEC dbo.uspPerfIo N'AdventureWorks2017', N'DRILL'
*/
