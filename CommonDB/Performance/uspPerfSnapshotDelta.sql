-- [Performance] 90 구간 스냅샷 델타 (한 장 요약) - 라이브 모니터링 주력
--   누적치가 아니라 "지금 이 N초 구간" 의 성능. 모든 지표를 두 번 찍어 차이만 보여주므로 피크 구간을 그대로 담는다.
--   [1] 처리량 / [2] 대기 TOP / [3] 파일 I/O / [4] SP / [5] 쿼리(query_hash) / [6] 인덱스 잠금·활동 / [7] 요약 판정
--   섹션 코드는 숫자이므로 @Section = NULL 이면 전부 출력한다. 피크 중 3~5회 반복 실행해 추이를 본다.
--   ※ WAITFOR DELAY 로 세션 하나를 @SampleSeconds 동안 점유하지만 조회는 모두 DMV 라 워크로드에 잠금을 걸지 않는다.
CREATE PROCEDURE [dbo].[uspPerfSnapshotDelta]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB). [1] DB 카운터 / [4] SP / [6] 인덱스
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 전체, '1,2,7'
	@SampleSeconds	INT				= 60		-- 측정 구간 (초, 1~3600)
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
	IF @SampleSeconds IS NULL OR @SampleSeconds NOT BETWEEN 1 AND 3600
	BEGIN
		RAISERROR(N'@SampleSeconds 는 1~3600 사이여야 합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	DECLARE @ExecInDB	NVARCHAR(300) = QUOTENAME(@DatabaseName) + N'.sys.sp_executesql',
			@Sql		NVARCHAR(MAX),
			@CpuCount	INT = (SELECT cpu_count FROM sys.dm_os_sys_info);

	BEGIN TRY
		PRINT N'===== [90] 구간 델타 / ' + @DatabaseName + N' / 측정 시작 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121)
			  + N' / 구간 ' + CAST(@SampleSeconds AS NVARCHAR(10)) + N'초 =====';

		/*==========================================================================================
		  스냅샷 1
		==========================================================================================*/
		DECLARE @Counters TABLE (cnt NVARCHAR(128) COLLATE DATABASE_DEFAULT PRIMARY KEY);
		INSERT INTO @Counters (cnt)
		VALUES	(N'Batch Requests/sec'), (N'Transactions/sec'), (N'Write Transactions/sec'),
				(N'SQL Compilations/sec'), (N'SQL Re-Compilations/sec'), (N'Logins/sec'),
				(N'Logouts/sec'), (N'Lock Waits/sec'), (N'Lock Wait Time (ms)'),
				(N'Number of Deadlocks/sec'), (N'Page reads/sec'), (N'Page writes/sec'),
				(N'Log Flushes/sec'), (N'Log Flush Wait Time'), (N'Log Bytes Flushed/sec'),
				(N'Page Splits/sec'), (N'Full Scans/sec'), (N'Index Searches/sec'),
				(N'Forwarded Records/sec'), (N'Workfiles Created/sec'), (N'Worktables Created/sec'),
				(N'Temp Tables Creation Rate'), (N'Page life expectancy'),
				(N'Memory Grants Pending'), (N'Processes blocked'), (N'User Connections');

		DECLARE @t0 DATETIME2 = SYSDATETIME();

		-- 성능 카운터
		DECLARE @pc1 TABLE (obj NVARCHAR(128) COLLATE DATABASE_DEFAULT, cnt NVARCHAR(128) COLLATE DATABASE_DEFAULT,
							inst NVARCHAR(128) COLLATE DATABASE_DEFAULT, val BIGINT);
		INSERT INTO @pc1
		SELECT	RTRIM(object_name), RTRIM(counter_name), RTRIM(instance_name), cntr_value
		FROM	sys.dm_os_performance_counters
		WHERE	RTRIM(counter_name) COLLATE DATABASE_DEFAULT IN (SELECT cnt FROM @Counters);

		-- 대기
		DECLARE @w1 TABLE (wait_type NVARCHAR(60) COLLATE DATABASE_DEFAULT PRIMARY KEY, tasks BIGINT, wait_ms BIGINT, signal_ms BIGINT);
		INSERT INTO @w1
		SELECT	wait_type, waiting_tasks_count, wait_time_ms, signal_wait_time_ms
		FROM	sys.dm_os_wait_stats;

		-- 파일 I/O
		DECLARE @io1 TABLE (database_id INT, file_id INT, reads BIGINT, writes BIGINT,
							bytes_read BIGINT, bytes_written BIGINT, stall_read BIGINT, stall_write BIGINT,
							PRIMARY KEY (database_id, file_id));
		INSERT INTO @io1
		SELECT	database_id, file_id, num_of_reads, num_of_writes,
				num_of_bytes_read, num_of_bytes_written, io_stall_read_ms, io_stall_write_ms
		FROM	sys.dm_io_virtual_file_stats(NULL, NULL);

		-- 대상 DB 의 SP
		DECLARE @ps1 TABLE (object_id INT PRIMARY KEY, execs BIGINT, worker BIGINT, elapsed BIGINT,
							reads BIGINT, writes BIGINT);
		INSERT INTO @ps1
		SELECT	ps.object_id, ps.execution_count, ps.total_worker_time, ps.total_elapsed_time,
				ps.total_logical_reads, ps.total_logical_writes
		FROM	sys.dm_exec_procedure_stats AS ps
		WHERE	ps.database_id = @DbId;

		-- 쿼리 (query_hash 단위 - 재컴파일로 plan_handle 이 바뀌어도 추적이 끊기지 않는다)
		DECLARE @qs1 TABLE (query_hash BINARY(8) PRIMARY KEY, execs BIGINT, worker BIGINT,
							elapsed BIGINT, reads BIGINT, writes BIGINT, rows_returned BIGINT);
		INSERT INTO @qs1
		SELECT	qs.query_hash,
				SUM(qs.execution_count), SUM(qs.total_worker_time), SUM(qs.total_elapsed_time),
				SUM(qs.total_logical_reads), SUM(qs.total_logical_writes), SUM(qs.total_rows)
		FROM	sys.dm_exec_query_stats AS qs
		GROUP BY qs.query_hash;

		-- 인덱스 잠금 / 활동 - [6] 은 대상 DB 동적 SQL 에서 읽으므로 #temp 에 담는다
		CREATE TABLE #ix1 (object_id INT, index_id INT, row_lock_wait BIGINT, row_lock_wait_ms BIGINT,
						   page_latch_ms BIGINT, leaf_insert BIGINT, leaf_delete BIGINT,
						   PRIMARY KEY (object_id, index_id));
		IF dbo.ufnPerfSectionEnabled(@Section, N'6') = 1
			INSERT INTO #ix1
			SELECT	os.object_id, os.index_id,
					SUM(os.row_lock_wait_count), SUM(os.row_lock_wait_in_ms),
					SUM(os.page_latch_wait_in_ms), SUM(os.leaf_insert_count), SUM(os.leaf_delete_count)
			FROM	sys.dm_db_index_operational_stats(@DbId, NULL, NULL, NULL) AS os
			GROUP BY os.object_id, os.index_id;

		/*==========================================================================================
		  구간 대기
		==========================================================================================*/
		DECLARE @Delay CHAR(8) = CONVERT(CHAR(8), DATEADD(SECOND, @SampleSeconds, CAST('00:00:00' AS TIME)), 108);
		WAITFOR DELAY @Delay;

		DECLARE @ElapsedSec DECIMAL(18,3) = DATEDIFF(MILLISECOND, @t0, SYSDATETIME()) / 1000.0;
		PRINT N'===== 측정 종료 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121)
			  + N' / 실제 경과 ' + CAST(@ElapsedSec AS NVARCHAR(20)) + N'초 =====';

		/*==========================================================================================
		  [1] 처리량 - 구간 내 초당 값
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'1') = 1
		BEGIN
			PRINT N'=== [1] 처리량 (구간 초당) ===';
			SELECT	[section]		= N'1',
					counter			= p2.cnt,
					instance		= p2.inst,
					delta			= p2.val - p1.val,
					per_sec			= CAST((p2.val - p1.val) / @ElapsedSec AS DECIMAL(18,2)),
					current_value	= p2.val,
					note			= CASE WHEN p2.cnt IN (N'Page life expectancy', N'Processes blocked',
														   N'Memory Grants Pending', N'User Connections')
										   THEN N'(순간값 - 델타 아님)' ELSE N'' END
			FROM (
				SELECT	obj = RTRIM(object_name) COLLATE DATABASE_DEFAULT,
						cnt = RTRIM(counter_name) COLLATE DATABASE_DEFAULT,
						inst = RTRIM(instance_name) COLLATE DATABASE_DEFAULT,
						val = cntr_value
				FROM	sys.dm_os_performance_counters
			) AS p2
			JOIN	@pc1 AS p1 ON p1.obj = p2.obj AND p1.cnt = p2.cnt AND p1.inst = p2.inst
			WHERE	p2.inst IN (N'', N'_Total', @DatabaseName)
			ORDER BY CASE p2.cnt WHEN N'Batch Requests/sec' THEN 0 WHEN N'Transactions/sec' THEN 1 ELSE 2 END,
					 p2.cnt, p2.inst;
		END

		/*==========================================================================================
		  [2] 구간 대기 TOP 20
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'2') = 1
		BEGIN
			PRINT N'=== [2] 구간 대기 TOP 20 ===';
			;WITH d AS (
				SELECT	wait_type	= w2.wait_type COLLATE DATABASE_DEFAULT,
						d_tasks		= w2.waiting_tasks_count - ISNULL(w1.tasks, 0),
						d_wait		= w2.wait_time_ms        - ISNULL(w1.wait_ms, 0),
						d_signal	= w2.signal_wait_time_ms - ISNULL(w1.signal_ms, 0)
				FROM	sys.dm_os_wait_stats AS w2
				LEFT JOIN @w1 AS w1 ON w1.wait_type = w2.wait_type COLLATE DATABASE_DEFAULT
				WHERE	w2.wait_type COLLATE DATABASE_DEFAULT NOT IN (SELECT wait_type FROM dbo.ufnPerfIgnoredWaitTypes())
			)
			SELECT TOP (20)
					[section]	= N'2',
					d.wait_type,
					waits		= d.d_tasks,
					wait_sec	= CAST(d.d_wait / 1000.0 AS DECIMAL(18,2)),
					avg_wait_ms	= CAST(1.0 * d.d_wait / NULLIF(d.d_tasks, 0) AS DECIMAL(18,2)),
					signal_sec	= CAST(d.d_signal / 1000.0 AS DECIMAL(18,2)),
					pct			= CAST(100.0 * d.d_wait / NULLIF(SUM(d.d_wait) OVER (), 0) AS DECIMAL(5,2)),
					-- 코어 전체가 구간 내내 쓸 수 있었던 시간 대비 대기 비중
					vs_cpu_time	= CAST(100.0 * d.d_wait / NULLIF(@ElapsedSec * 1000.0 * @CpuCount, 0) AS DECIMAL(6,2)),
					next_proc	= CASE
									  WHEN d.wait_type LIKE N'LCK[_]M[_]%'            THEN N'uspPerfLocking'
									  WHEN d.wait_type = N'SOS_SCHEDULER_YIELD'       THEN N'uspPerfCpu'
									  WHEN d.wait_type LIKE N'CX%'                    THEN N'uspPerfCpu'
									  WHEN d.wait_type LIKE N'PAGEIOLATCH%'           THEN N'uspPerfIo / uspPerfMemory'
									  WHEN d.wait_type IN (N'WRITELOG', N'LOGBUFFER') THEN N'uspPerfTransactionLog / uspPerfIo'
									  WHEN d.wait_type LIKE N'PAGELATCH%'             THEN N'uspPerfTempDb / uspPerfIndex'
									  WHEN d.wait_type LIKE N'RESOURCE_SEMAPHORE%'    THEN N'uspPerfMemory'
									  WHEN d.wait_type = N'THREADPOOL'                THEN N'uspPerfCpu / uspPerfSession'
									  WHEN d.wait_type = N'ASYNC_NETWORK_IO'          THEN N'uspPerfSession'
									  ELSE N'' END
			FROM	d
			WHERE	d.d_wait > 0
			ORDER BY d.d_wait DESC;
		END

		/*==========================================================================================
		  [3] 구간 파일 I/O
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'3') = 1
		BEGIN
			PRINT N'=== [3] 구간 파일 I/O ===';
			SELECT	[section]		= N'3',
					db_name			= DB_NAME(v2.database_id),
					file_type		= mf.type_desc,
					logical_name	= mf.name,
					reads			= v2.num_of_reads - i1.reads,
					writes			= v2.num_of_writes - i1.writes,
					reads_per_sec	= CAST((v2.num_of_reads - i1.reads) / @ElapsedSec AS DECIMAL(12,2)),
					writes_per_sec	= CAST((v2.num_of_writes - i1.writes) / @ElapsedSec AS DECIMAL(12,2)),
					read_mb			= CAST((v2.num_of_bytes_read - i1.bytes_read) / 1048576.0 AS DECIMAL(12,2)),
					written_mb		= CAST((v2.num_of_bytes_written - i1.bytes_written) / 1048576.0 AS DECIMAL(12,2)),
					avg_read_ms		= CAST(1.0 * (v2.io_stall_read_ms - i1.stall_read)
										   / NULLIF(v2.num_of_reads - i1.reads, 0) AS DECIMAL(10,2)),
					avg_write_ms	= CAST(1.0 * (v2.io_stall_write_ms - i1.stall_write)
										   / NULLIF(v2.num_of_writes - i1.writes, 0) AS DECIMAL(10,2)),
					verdict			= CASE WHEN mf.type_desc = N'LOG'
												AND 1.0 * (v2.io_stall_write_ms - i1.stall_write)
													/ NULLIF(v2.num_of_writes - i1.writes, 0) > 5
										   THEN N'!! 구간 내 로그 쓰기 지연 > 5ms' ELSE N'OK' END
			FROM	sys.dm_io_virtual_file_stats(NULL, NULL) AS v2
			JOIN	@io1 AS i1 ON i1.database_id = v2.database_id AND i1.file_id = v2.file_id
			JOIN	sys.master_files AS mf ON mf.database_id = v2.database_id AND mf.file_id = v2.file_id
			WHERE	v2.num_of_reads + v2.num_of_writes > i1.reads + i1.writes
			ORDER BY (v2.num_of_reads + v2.num_of_writes) - (i1.reads + i1.writes) DESC;
		END

		/*==========================================================================================
		  [4] 구간 내 SP 실행 (대상 DB) - 구간 중 계획이 캐시에서 빠지면 델타가 음수/누락일 수 있다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'4') = 1
		BEGIN
			PRINT N'=== [4] 구간 SP 실행 ===';
			SELECT	[section]		= N'4',
					proc_name		= OBJECT_NAME(ps2.object_id, ps2.database_id),
					execs			= ps2.execution_count - ISNULL(p1.execs, 0),
					exec_per_sec	= CAST((ps2.execution_count - ISNULL(p1.execs, 0)) / @ElapsedSec AS DECIMAL(12,2)),
					avg_elapsed_ms	= CAST((ps2.total_elapsed_time - ISNULL(p1.elapsed, 0)) / 1000.0
										   / NULLIF(ps2.execution_count - ISNULL(p1.execs, 0), 0) AS DECIMAL(18,3)),
					avg_cpu_ms		= CAST((ps2.total_worker_time - ISNULL(p1.worker, 0)) / 1000.0
										   / NULLIF(ps2.execution_count - ISNULL(p1.execs, 0), 0) AS DECIMAL(18,3)),
					avg_wait_ms		= CAST(((ps2.total_elapsed_time - ISNULL(p1.elapsed, 0))
											- (ps2.total_worker_time - ISNULL(p1.worker, 0))) / 1000.0
										   / NULLIF(ps2.execution_count - ISNULL(p1.execs, 0), 0) AS DECIMAL(18,3)),
					avg_logical_rd	= (ps2.total_logical_reads - ISNULL(p1.reads, 0))
									  / NULLIF(ps2.execution_count - ISNULL(p1.execs, 0), 0),
					avg_writes		= (ps2.total_logical_writes - ISNULL(p1.writes, 0))
									  / NULLIF(ps2.execution_count - ISNULL(p1.execs, 0), 0),
					total_cpu_sec	= CAST((ps2.total_worker_time - ISNULL(p1.worker, 0)) / 1000000.0 AS DECIMAL(18,3))
			FROM	sys.dm_exec_procedure_stats AS ps2
			LEFT JOIN @ps1 AS p1 ON p1.object_id = ps2.object_id
			WHERE	ps2.database_id = @DbId
			AND		ps2.execution_count - ISNULL(p1.execs, 0) > 0
			ORDER BY ps2.total_elapsed_time - ISNULL(p1.elapsed, 0) DESC;
		END

		/*==========================================================================================
		  [5] 구간 내 자원을 가장 많이 쓴 쿼리 - query_hash 단위 델타 (인스턴스 전체)
		      누적 상위(uspPerfQueryPlan [B])와 다를 때가 중요하다 - 지금만 튀는 쿼리가 여기 드러난다.
		      cpu_vs_window_pct 가 100 에 근접하면 그 쿼리 하나가 서버를 먹고 있는 것
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'5') = 1
		BEGIN
			PRINT N'=== [5] 구간 상위 쿼리 (경과시간 순 20) ===';
			;WITH qs2 AS (
				SELECT	qs.query_hash,
						execs			= SUM(qs.execution_count),
						worker			= SUM(qs.total_worker_time),
						elapsed			= SUM(qs.total_elapsed_time),
						reads			= SUM(qs.total_logical_reads),
						writes			= SUM(qs.total_logical_writes),
						rows_returned	= SUM(qs.total_rows)
				FROM	sys.dm_exec_query_stats AS qs
				GROUP BY qs.query_hash
			),
			d AS (
				SELECT	qs2.query_hash,
						d_execs		= qs2.execs         - ISNULL(q1.execs, 0),
						d_worker	= qs2.worker        - ISNULL(q1.worker, 0),
						d_elapsed	= qs2.elapsed       - ISNULL(q1.elapsed, 0),
						d_reads		= qs2.reads         - ISNULL(q1.reads, 0),
						d_writes	= qs2.writes        - ISNULL(q1.writes, 0),
						d_rows		= qs2.rows_returned - ISNULL(q1.rows_returned, 0)
				FROM	qs2
				LEFT JOIN @qs1 AS q1 ON q1.query_hash = qs2.query_hash
			)
			SELECT TOP (20)
					[section]			= N'5',
					d.query_hash,
					execs				= d.d_execs,
					exec_per_sec		= CAST(d.d_execs / @ElapsedSec AS DECIMAL(12,2)),
					total_elapsed_sec	= CAST(d.d_elapsed / 1000000.0 AS DECIMAL(18,3)),
					total_cpu_sec		= CAST(d.d_worker / 1000000.0 AS DECIMAL(18,3)),
					avg_elapsed_ms		= CAST(d.d_elapsed / 1000.0 / NULLIF(d.d_execs, 0) AS DECIMAL(18,3)),
					avg_cpu_ms			= CAST(d.d_worker / 1000.0 / NULLIF(d.d_execs, 0) AS DECIMAL(18,3)),
					avg_logical_rd		= d.d_reads / NULLIF(d.d_execs, 0),
					avg_writes			= d.d_writes / NULLIF(d.d_execs, 0),
					avg_rows			= d.d_rows / NULLIF(d.d_execs, 0),
					cpu_vs_window_pct	= CAST(100.0 * d.d_worker / 1000000.0 / NULLIF(@ElapsedSec * @CpuCount, 0) AS DECIMAL(6,2)),
					db_name				= DB_NAME(t.dbid),
					proc_name			= ISNULL(OBJECT_NAME(t.objectid, t.dbid), N'(adhoc)'),
					stmt				= t.stmt
			FROM	d
			OUTER APPLY (
				SELECT TOP (1) st.dbid, st.objectid,
						stmt = SUBSTRING(st.text, q3.statement_start_offset / 2 + 1,
								   (CASE WHEN q3.statement_end_offset = -1 THEN DATALENGTH(st.text)
										 ELSE q3.statement_end_offset END - q3.statement_start_offset) / 2 + 1)
				FROM	sys.dm_exec_query_stats AS q3
				CROSS APPLY sys.dm_exec_sql_text(q3.sql_handle) AS st
				WHERE	q3.query_hash = d.query_hash
			) AS t
			WHERE	d.d_execs > 0
			ORDER BY d.d_elapsed DESC;
		END

		/*==========================================================================================
		  [6] 구간 내 인덱스 잠금 경합 / 활동 증가분 (대상 DB)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'6') = 1
		BEGIN
			PRINT N'=== [6] 구간 인덱스 잠금/래치 증가분 (' + @DatabaseName + N') ===';
			SET @Sql = N'
			;WITH os2 AS (
				SELECT	os.object_id, os.index_id,
						row_lock_wait		= SUM(os.row_lock_wait_count),
						row_lock_wait_ms	= SUM(os.row_lock_wait_in_ms),
						page_latch_ms		= SUM(os.page_latch_wait_in_ms),
						leaf_insert			= SUM(os.leaf_insert_count),
						leaf_delete			= SUM(os.leaf_delete_count)
				FROM	sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
				WHERE	OBJECTPROPERTY(os.object_id, ''IsUserTable'') = 1
				GROUP BY os.object_id, os.index_id
			)
			SELECT	[section]			= N''6'',
					table_name			= OBJECT_SCHEMA_NAME(os2.object_id) + N''.'' + OBJECT_NAME(os2.object_id),
					index_name			= ISNULL(i.name, N''(heap)''),
					row_lock_waits		= os2.row_lock_wait - ISNULL(x1.row_lock_wait, 0),
					row_lock_wait_ms	= os2.row_lock_wait_ms - ISNULL(x1.row_lock_wait_ms, 0),
					avg_row_lock_ms		= CAST(1.0 * (os2.row_lock_wait_ms - ISNULL(x1.row_lock_wait_ms, 0))
											   / NULLIF(os2.row_lock_wait - ISNULL(x1.row_lock_wait, 0), 0) AS DECIMAL(12,2)),
					page_latch_ms		= os2.page_latch_ms - ISNULL(x1.page_latch_ms, 0),
					leaf_inserts		= os2.leaf_insert - ISNULL(x1.leaf_insert, 0),
					leaf_deletes		= os2.leaf_delete - ISNULL(x1.leaf_delete, 0),
					insert_per_sec		= CAST((os2.leaf_insert - ISNULL(x1.leaf_insert, 0)) / @ElapsedSec AS DECIMAL(12,2)),
					delete_per_sec		= CAST((os2.leaf_delete - ISNULL(x1.leaf_delete, 0)) / @ElapsedSec AS DECIMAL(12,2))
			FROM	os2
			JOIN	sys.indexes AS i ON i.object_id = os2.object_id AND i.index_id = os2.index_id
			LEFT JOIN #ix1 AS x1 ON x1.object_id = os2.object_id AND x1.index_id = os2.index_id
			WHERE	os2.row_lock_wait_ms - ISNULL(x1.row_lock_wait_ms, 0) > 0
			OR		os2.page_latch_ms - ISNULL(x1.page_latch_ms, 0) > 0
			OR		os2.leaf_insert - ISNULL(x1.leaf_insert, 0) > 0
			OR		os2.leaf_delete - ISNULL(x1.leaf_delete, 0) > 0
			ORDER BY row_lock_wait_ms DESC, leaf_inserts DESC;';
			EXEC @ExecInDB @Sql, N'@ElapsedSec DECIMAL(18,3)', @ElapsedSec = @ElapsedSec;
		END

		/*==========================================================================================
		  [7] 한 줄 요약 판정
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'7') = 1
		BEGIN
			PRINT N'=== [7] 구간 요약 ===';
			;WITH pc2 AS (
				SELECT	cnt = RTRIM(counter_name) COLLATE DATABASE_DEFAULT,
						inst = RTRIM(instance_name) COLLATE DATABASE_DEFAULT,
						val = cntr_value
				FROM	sys.dm_os_performance_counters
			),
			delta AS (
				SELECT	batch		= (SELECT TOP (1) p2.val FROM pc2 p2 WHERE p2.cnt = N'Batch Requests/sec')
									- (SELECT TOP (1) p1.val FROM @pc1 p1 WHERE p1.cnt = N'Batch Requests/sec'),
						tran_cnt	= (SELECT TOP (1) p2.val FROM pc2 p2 WHERE p2.cnt = N'Transactions/sec' AND p2.inst = N'_Total')
									- (SELECT TOP (1) p1.val FROM @pc1 p1 WHERE p1.cnt = N'Transactions/sec' AND p1.inst = N'_Total'),
						compile		= (SELECT TOP (1) p2.val FROM pc2 p2 WHERE p2.cnt = N'SQL Compilations/sec')
									- (SELECT TOP (1) p1.val FROM @pc1 p1 WHERE p1.cnt = N'SQL Compilations/sec'),
						deadlock	= (SELECT TOP (1) p2.val FROM pc2 p2 WHERE p2.cnt = N'Number of Deadlocks/sec' AND p2.inst = N'_Total')
									- (SELECT TOP (1) p1.val FROM @pc1 p1 WHERE p1.cnt = N'Number of Deadlocks/sec' AND p1.inst = N'_Total'),
						lockwait	= (SELECT TOP (1) p2.val FROM pc2 p2 WHERE p2.cnt = N'Lock Wait Time (ms)' AND p2.inst = N'_Total')
									- (SELECT TOP (1) p1.val FROM @pc1 p1 WHERE p1.cnt = N'Lock Wait Time (ms)' AND p1.inst = N'_Total'),
						blocked		= (SELECT TOP (1) p2.val FROM pc2 p2 WHERE p2.cnt = N'Processes blocked'),
						ple			= (SELECT TOP (1) p2.val FROM pc2 p2 WHERE p2.cnt = N'Page life expectancy' AND p2.inst = N''),
						grants		= (SELECT TOP (1) p2.val FROM pc2 p2 WHERE p2.cnt = N'Memory Grants Pending')
			)
			SELECT	[section]		= N'7',
					sample_sec		= @ElapsedSec,
					batch_per_sec	= CAST(d.batch / @ElapsedSec AS DECIMAL(12,2)),
					tran_per_sec	= CAST(d.tran_cnt / @ElapsedSec AS DECIMAL(12,2)),
					compile_per_sec	= CAST(d.compile / @ElapsedSec AS DECIMAL(12,2)),
					compile_pct		= CAST(100.0 * d.compile / NULLIF(d.batch, 0) AS DECIMAL(5,2)),
					deadlocks		= d.deadlock,
					lock_wait_sec	= CAST(d.lockwait / 1000.0 AS DECIMAL(18,2)),
					blocked_now		= d.blocked,
					ple_now			= d.ple,
					grants_pending	= d.grants,
					active_requests	= (SELECT COUNT(*) FROM sys.dm_exec_requests AS r2
									   JOIN sys.dm_exec_sessions AS s2 ON s2.session_id = r2.session_id
									   WHERE s2.is_user_process = 1 AND r2.session_id <> @@SPID),
					verdict			= CASE
										  WHEN d.deadlock > 0                       THEN N'!! 구간 내 데드락 발생 → uspPerfLocking [D3]'
										  WHEN d.blocked > 0                        THEN N'!! 블로킹 진행 중 → uspPerfLocking [B]'
										  WHEN d.grants > 0                         THEN N'!! 메모리 그랜트 대기 → uspPerfMemory [E]'
										  WHEN 100.0 * d.compile / NULLIF(d.batch, 0) > 10
																					THEN N'!! 컴파일 과다 → uspPerfQueryPlan [D5]'
										  WHEN d.lockwait / 1000.0 > @ElapsedSec    THEN N'!! 잠금 대기가 구간 길이 초과 → uspPerfLocking'
										  ELSE N'특이사항 없음 - [2] 대기 TOP 확인' END
			FROM	delta AS d;
		END

		DROP TABLE #ix1;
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
EXEC dbo.uspPerfSnapshotDelta N'AdventureWorks2017', NULL, 10
EXEC dbo.uspPerfSnapshotDelta N'AdventureWorks2017', N'1,2,7', 30
*/
