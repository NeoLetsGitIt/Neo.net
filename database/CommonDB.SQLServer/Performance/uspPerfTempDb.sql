-- [Performance] 10 tempdb
--   임시 테이블·테이블 변수·정렬·해시·버전 스토어가 모두 여기로 모인다.
--   임시 객체가 초당 수백 번 만들어지면 "공간" 이 아니라 할당 페이지 경합(PAGELATCH_UP 2:1:1 등)에서 먼저 무너진다.
--   [수집]  A~E   : 공간 구성 / 파일별 / 세션별 사용 / 할당 경합 / 버전 스토어
--   [DRILL] D1~D6 : 실행 중 요청 사용량 / 스필 쿼리 / tempdb 내 객체 / 임시 객체 카운터 / 메타데이터 경합 / 임시객체를 쓰는 SP
CREATE PROCEDURE [dbo].[uspPerfTempDb]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB). [D6] 대상
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
	@ModuleFilter	NVARCHAR(200)	= NULL		-- [D6] SP 이름 패턴. NULL = 전체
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
		PRINT N'===== [10] tempdb / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] tempdb 전체 공간 구성
		      user_objects: #임시테이블, @테이블변수 / internal_objects: 정렬·해시·스풀 / version_store: RCSI·SNAPSHOT·트리거
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] tempdb 공간 구성 ===';
			SELECT	[section]			= N'A',
					total_mb			= CAST(SUM(fs.total_page_count) * 8 / 1024.0 AS DECIMAL(12,2)),
					allocated_mb		= CAST(SUM(fs.allocated_extent_page_count) * 8 / 1024.0 AS DECIMAL(12,2)),
					free_mb				= CAST(SUM(fs.unallocated_extent_page_count) * 8 / 1024.0 AS DECIMAL(12,2)),
					user_obj_mb			= CAST(SUM(fs.user_object_reserved_page_count) * 8 / 1024.0 AS DECIMAL(12,2)),
					internal_obj_mb		= CAST(SUM(fs.internal_object_reserved_page_count) * 8 / 1024.0 AS DECIMAL(12,2)),
					version_store_mb	= CAST(SUM(fs.version_store_reserved_page_count) * 8 / 1024.0 AS DECIMAL(12,2)),
					mixed_extent_mb		= CAST(SUM(fs.mixed_extent_page_count) * 8 / 1024.0 AS DECIMAL(12,2)),
					used_pct			= CAST(100.0 * SUM(fs.allocated_extent_page_count) / NULLIF(SUM(fs.total_page_count), 0) AS DECIMAL(5,2))
			FROM	tempdb.sys.dm_db_file_space_usage AS fs;
		END

		/*==========================================================================================
		  [B] tempdb 파일별 사용/지연 - 한 파일만 크게 쓰이면 균등 할당이 깨진 것 (uspPerfInstanceConfig [E])
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] tempdb 파일별 ===';
			SELECT	[section]			= N'B',
					file_id				= fs.file_id,
					logical_name		= mf.name,
					mf.physical_name,
					size_mb				= CAST(fs.total_page_count * 8 / 1024.0 AS DECIMAL(12,2)),
					allocated_mb		= CAST(fs.allocated_extent_page_count * 8 / 1024.0 AS DECIMAL(12,2)),
					free_mb				= CAST(fs.unallocated_extent_page_count * 8 / 1024.0 AS DECIMAL(12,2)),
					user_obj_mb			= CAST(fs.user_object_reserved_page_count * 8 / 1024.0 AS DECIMAL(12,2)),
					internal_obj_mb		= CAST(fs.internal_object_reserved_page_count * 8 / 1024.0 AS DECIMAL(12,2)),
					version_store_mb	= CAST(fs.version_store_reserved_page_count * 8 / 1024.0 AS DECIMAL(12,2)),
					reads				= vfs.num_of_reads,
					writes				= vfs.num_of_writes,
					avg_read_stall_ms	= CAST(1.0 * vfs.io_stall_read_ms / NULLIF(vfs.num_of_reads, 0) AS DECIMAL(10,2)),
					avg_write_stall_ms	= CAST(1.0 * vfs.io_stall_write_ms / NULLIF(vfs.num_of_writes, 0) AS DECIMAL(10,2)),
					growth				= CASE mf.is_percent_growth WHEN 1 THEN CAST(mf.growth AS NVARCHAR(10)) + N' %'
																	ELSE CAST(mf.growth / 128 AS NVARCHAR(10)) + N' MB' END
			FROM	tempdb.sys.dm_db_file_space_usage AS fs
			JOIN	tempdb.sys.database_files AS mf ON mf.file_id = fs.file_id
			LEFT JOIN sys.dm_io_virtual_file_stats(2, NULL) AS vfs ON vfs.file_id = fs.file_id
			ORDER BY fs.file_id;
		END

		/*==========================================================================================
		  [C] 세션별 tempdb 사용 - 할당 - 해제 = 현재 점유
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] 세션별 tempdb 사용 상위 25 ===';
			SELECT TOP (25)
					[section]			= N'C',
					su.session_id,
					user_obj_alloc_mb	= CAST(su.user_objects_alloc_page_count * 8 / 1024.0 AS DECIMAL(12,2)),
					user_obj_net_mb		= CAST((su.user_objects_alloc_page_count - su.user_objects_dealloc_page_count) * 8 / 1024.0 AS DECIMAL(12,2)),
					internal_alloc_mb	= CAST(su.internal_objects_alloc_page_count * 8 / 1024.0 AS DECIMAL(12,2)),
					internal_net_mb		= CAST((su.internal_objects_alloc_page_count - su.internal_objects_dealloc_page_count) * 8 / 1024.0 AS DECIMAL(12,2)),
					total_net_mb		= CAST((su.user_objects_alloc_page_count - su.user_objects_dealloc_page_count
											   + su.internal_objects_alloc_page_count - su.internal_objects_dealloc_page_count)
											   * 8 / 1024.0 AS DECIMAL(12,2)),
					s.status, s.host_name, s.program_name, s.login_name,
					s.open_transaction_count,
					proc_name			= OBJECT_NAME(st.objectid, st.dbid),
					stmt				= SUBSTRING(ISNULL(st.text, bt.text), 1, 400)
			FROM	tempdb.sys.dm_db_session_space_usage AS su
			LEFT JOIN sys.dm_exec_sessions AS s ON s.session_id = su.session_id
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = su.session_id
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = su.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
			WHERE	su.session_id > 50
			AND		(su.user_objects_alloc_page_count > 0 OR su.internal_objects_alloc_page_count > 0)
			ORDER BY su.user_objects_alloc_page_count + su.internal_objects_alloc_page_count DESC;
		END

		/*==========================================================================================
		  [D] 할당 페이지 경합 (현재 대기) - 2:파일:1 = PFS, 2 = GAM, 3 = SGAM
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] tempdb 할당 경합 (현재 대기) ===';
			SELECT	[section]	= N'D',
					wt.session_id,
					wt.wait_type,
					wait_ms		= wt.wait_duration_ms,
					wt.resource_description,
					page_kind	= CASE
									  WHEN wt.resource_description LIKE N'2:%:1' THEN N'PFS'
									  WHEN wt.resource_description LIKE N'2:%:2' THEN N'GAM'
									  WHEN wt.resource_description LIKE N'2:%:3' THEN N'SGAM'
									  ELSE N'tempdb 일반 페이지' END,
					proc_name	= OBJECT_NAME(st.objectid, st.dbid),
					host		= s.host_name,
					stmt		= SUBSTRING(st.text, 1, 300)
			FROM	sys.dm_os_waiting_tasks AS wt
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = wt.session_id
			LEFT JOIN sys.dm_exec_sessions AS s ON s.session_id = wt.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	wt.wait_type LIKE N'PAGELATCH%'
			AND		wt.resource_description LIKE N'2:%'
			ORDER BY wt.wait_duration_ms DESC;

			PRINT N'--- [D-2] tempdb 관련 누적 대기 ---';
			SELECT	[section]	= N'D-2',
					ws.wait_type, ws.waiting_tasks_count,
					wait_sec	= CAST(ws.wait_time_ms / 1000.0 AS DECIMAL(18,1)),
					avg_wait_ms	= CAST(1.0 * ws.wait_time_ms / NULLIF(ws.waiting_tasks_count, 0) AS DECIMAL(18,3))
			FROM	sys.dm_os_wait_stats AS ws
			WHERE	ws.wait_type IN (N'PAGELATCH_UP', N'PAGELATCH_EX', N'PAGELATCH_SH', N'IO_COMPLETION')
			AND		ws.waiting_tasks_count > 0
			ORDER BY ws.wait_time_ms DESC;
		END

		/*==========================================================================================
		  [E] 버전 스토어 - 긴 트랜잭션 하나가 버전을 붙잡으면 tempdb 가 계속 커진다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] 버전 스토어 (DB별) ===';
			SELECT	[section]	= N'E',
					db_name		= DB_NAME(tv.database_id),
					reserved_mb	= CAST(tv.reserved_page_count * 8 / 1024.0 AS DECIMAL(12,2)),
					tv.reserved_space_kb
			FROM	sys.dm_tran_version_store_space_usage AS tv
			ORDER BY tv.reserved_page_count DESC;

			PRINT N'--- [E-2] 가장 오래된 스냅샷 트랜잭션 (버전 정리를 막는 세션) ---';
			SELECT TOP (10)
					[section]	= N'E-2',
					sn.session_id,
					elapsed_sec	= sn.elapsed_time_seconds,
					sn.transaction_sequence_num,
					sn.first_snapshot_sequence_num,
					sn.is_snapshot,
					s.host_name, s.program_name, s.login_name, s.status,
					last_sql	= SUBSTRING(bt.text, 1, 400)
			FROM	sys.dm_tran_active_snapshot_database_transactions AS sn
			LEFT JOIN sys.dm_exec_sessions AS s ON s.session_id = sn.session_id
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = sn.session_id
			OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
			ORDER BY sn.elapsed_time_seconds DESC;
		END

		/*==========================================================================================
		  [D1] 지금 실행 중인 요청의 tempdb 사용 - 태스크 단위
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			PRINT N'=== [D1] DRILL: 실행 중 요청의 tempdb 사용 ===';
			;WITH tu AS (
				SELECT	session_id, request_id,
						internal_alloc	= SUM(internal_objects_alloc_page_count),
						internal_dealloc= SUM(internal_objects_dealloc_page_count),
						user_alloc		= SUM(user_objects_alloc_page_count),
						user_dealloc	= SUM(user_objects_dealloc_page_count)
				FROM	tempdb.sys.dm_db_task_space_usage
				WHERE	session_id > 50
				GROUP BY session_id, request_id
			)
			SELECT TOP (25)
					[section]		= N'D1',
					tu.session_id, tu.request_id,
					internal_net_mb	= CAST((tu.internal_alloc - tu.internal_dealloc) * 8 / 1024.0 AS DECIMAL(12,2)),
					user_net_mb		= CAST((tu.user_alloc - tu.user_dealloc) * 8 / 1024.0 AS DECIMAL(12,2)),
					elapsed_ms		= r.total_elapsed_time,
					r.cpu_time, r.logical_reads, r.writes,
					r.wait_type, r.blocking_session_id,
					proc_name		= OBJECT_NAME(st.objectid, st.dbid),
					host			= s.host_name,
					program			= s.program_name,
					stmt			= SUBSTRING(st.text, r.statement_start_offset / 2 + 1,
										  (CASE WHEN r.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE r.statement_end_offset END - r.statement_start_offset) / 2 + 1),
					query_plan		= qp.query_plan
			FROM	tu
			JOIN	sys.dm_exec_requests AS r ON r.session_id = tu.session_id AND r.request_id = tu.request_id
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = tu.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			OUTER APPLY sys.dm_exec_query_plan(r.plan_handle) AS qp
			WHERE	tu.internal_alloc > 0 OR tu.user_alloc > 0
			ORDER BY tu.internal_alloc + tu.user_alloc DESC;
		END

		/*==========================================================================================
		  [D2] 스필(Spill) 발생 쿼리 (누적) - 그랜트가 모자라 tempdb 로 쏟아낸 문장 (통계 부정확 → uspPerfStatistics)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 스필 발생 쿼리 (누적) ===';
			SELECT TOP (20)
					[section]		= N'D2',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					db_name			= DB_NAME(st.dbid),
					qs.execution_count,
					total_spills	= qs.total_spills,
					avg_spills		= qs.total_spills / NULLIF(qs.execution_count, 0),
					max_spills		= qs.max_spills,
					avg_grant_mb	= CAST(qs.total_grant_kb / 1024.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(12,2)),
					avg_used_mb		= CAST(qs.total_used_grant_kb / 1024.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(12,2)),
					avg_elapsed_ms	= CAST(qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					stmt			= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
										  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			WHERE	qs.total_spills > 0
			ORDER BY qs.total_spills DESC;
		END

		/*==========================================================================================
		  [D3] 지금 tempdb 에 존재하는 임시 객체 - #로 시작하면 임시테이블, 나머지는 테이블변수/내부 작업 테이블
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			-- 다른 세션이 임시 객체를 만들고 지우는 동안 읽으면 601 (데이터 이동으로 NOLOCK 스캔 중단) 이 난다.
			-- 잠금을 기다리는 대신 다시 읽는다. 한 번에 담아 두 결과가 같은 시점을 본다 (이 테이블 변수도 하나로 세어진다)
			DECLARE @TempObject TABLE
			(
				object_id		INT				NOT NULL,
				object_name		SYSNAME			NOT NULL,
				create_date		DATETIME		NOT NULL,
				index_id		INT				NULL,
				row_count		BIGINT			NULL,
				used_page_count	BIGINT			NULL
			);
			DECLARE @Retry INT = 0;
			WHILE 1 = 1
			BEGIN
				BEGIN TRY
					INSERT	@TempObject (object_id, object_name, create_date, index_id, row_count, used_page_count)
					SELECT	o.object_id, o.name, o.create_date, ps.index_id, ps.row_count, ps.used_page_count
					FROM	tempdb.sys.objects AS o
					LEFT JOIN tempdb.sys.dm_db_partition_stats AS ps ON ps.object_id = o.object_id
					WHERE	o.type = N'U';
					BREAK;
				END TRY
				BEGIN CATCH
					SET @Retry += 1;
					IF ERROR_NUMBER() <> 601 OR @Retry >= 20 OR XACT_STATE() = -1
						THROW;
				END CATCH
			END

			PRINT N'=== [D3] DRILL: tempdb 내 객체 요약 ===';
			SELECT	[section]	= N'D3',
					obj_kind	= CASE WHEN o.object_name LIKE N'#%' THEN N'#임시테이블/테이블변수' ELSE N'기타(내부)' END,
					obj_count	= COUNT(DISTINCT o.object_id),
					total_mb	= CAST(SUM(o.used_page_count) * 8 / 1024.0 AS DECIMAL(12,2))
			FROM	@TempObject AS o
			GROUP BY CASE WHEN o.object_name LIKE N'#%' THEN N'#임시테이블/테이블변수' ELSE N'기타(내부)' END;

			PRINT N'--- [D3-2] 큰 임시 객체 상위 20 ---';
			SELECT TOP (20)
					[section]	= N'D3-2',
					o.object_name,
					o.create_date,
					age_sec		= DATEDIFF(SECOND, o.create_date, GETDATE()),
					rows		= SUM(CASE WHEN o.index_id IN (0, 1) THEN o.row_count ELSE 0 END),
					used_mb		= CAST(SUM(o.used_page_count) * 8 / 1024.0 AS DECIMAL(12,2))
			FROM	@TempObject AS o
			WHERE	o.index_id IS NOT NULL
			GROUP BY o.object_name, o.create_date
			ORDER BY SUM(o.used_page_count) DESC;
		END

		/*==========================================================================================
		  [D4] 임시 객체 생성/정리 카운터 - Temp Tables For Destruction 이 쌓이면 임시테이블 캐싱이 깨진 것
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 임시 객체 생성/정리 카운터 ===';
			SELECT	[section]		= N'D4',
					counter_name	= RTRIM(counter_name),
					cntr_value
			FROM	sys.dm_os_performance_counters
			WHERE	counter_name IN (N'Temp Tables Creation Rate', N'Temp Tables For Destruction',
									 N'Worktables Created/sec', N'Workfiles Created/sec',
									 N'Worktables From Cache Ratio', N'Worktables From Cache Base',
									 N'Active Temp Tables');
		END

		/*==========================================================================================
		  [D5] tempdb 메타데이터 경합 - 2019+ 는 tempdb metadata memory-optimized 옵션으로 해소 가능
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: tempdb 메타데이터 경합 ===';
			SELECT	[section]		= N'D5',
					wt.session_id, wt.wait_type,
					wait_ms			= wt.wait_duration_ms,
					wt.resource_description,
					object_guess	= CASE WHEN wt.resource_description LIKE N'2:1:%' THEN N'tempdb 시스템 페이지' ELSE N'-' END,
					proc_name		= OBJECT_NAME(st.objectid, st.dbid),
					stmt			= SUBSTRING(st.text, 1, 300),
					metadata_memory_optimized = SERVERPROPERTY('IsTempdbMetadataMemoryOptimized')
			FROM	sys.dm_os_waiting_tasks AS wt
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = wt.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	(wt.wait_type LIKE N'PAGELATCH%' AND wt.resource_description LIKE N'2:1:%')
			OR		(wt.wait_type IN (N'LCK_M_X', N'LCK_M_SCH_M') AND wt.resource_description LIKE N'%dbid=2 %')
			ORDER BY wt.wait_duration_ms DESC;

			SELECT	[section] = N'D5-2', metadata_memory_optimized = SERVERPROPERTY('IsTempdbMetadataMemoryOptimized');
		END

		/*==========================================================================================
		  [D6] tempdb 를 쓰는 SP 식별 - 정적 탐지 (대상 DB 의 임시테이블 / 테이블변수 사용처)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D6') = 1
		BEGIN
			PRINT N'=== [D6] DRILL: 임시객체를 쓰는 SP (' + @DatabaseName + N') ===';
			SET @Sql = N'
			SELECT	[section]		= N''D6'',
					proc_name		= OBJECT_SCHEMA_NAME(m.object_id) + N''.'' + OBJECT_NAME(m.object_id),
					uses_temp		= CASE WHEN m.definition LIKE N''%CREATE TABLE #%'' THEN 1 ELSE 0 END,
					uses_tablevar	= CASE WHEN m.definition LIKE N''%DECLARE%TABLE%''  THEN 1 ELSE 0 END,
					uses_orderby	= CASE WHEN m.definition LIKE N''%ORDER BY%''       THEN 1 ELSE 0 END,
					uses_distinct	= CASE WHEN m.definition LIKE N''%DISTINCT%''       THEN 1 ELSE 0 END,
					uses_union		= CASE WHEN m.definition LIKE N''%UNION%''          THEN 1 ELSE 0 END,
					exec_count		= ps.execution_count,
					avg_elapsed_ms	= CAST(ps.total_elapsed_time / 1000.0 / NULLIF(ps.execution_count, 0) AS DECIMAL(18,3))
			FROM	sys.sql_modules AS m
			JOIN	sys.objects AS o ON o.object_id = m.object_id AND o.type = N''P''
			LEFT JOIN sys.dm_exec_procedure_stats AS ps
				   ON ps.object_id = m.object_id AND ps.database_id = DB_ID()
			WHERE	(m.definition LIKE N''%CREATE TABLE #%'' OR m.definition LIKE N''%DECLARE%TABLE%'')
			AND		(@ModuleFilter IS NULL OR OBJECT_NAME(m.object_id) LIKE @ModuleFilter)
			-- 실행 통계가 있는(= 실제로 도는) SP 를 위로 올린다
			ORDER BY ISNULL(ps.total_elapsed_time, 0) DESC, proc_name;';
			EXEC @ExecInDB @Sql, N'@ModuleFilter NVARCHAR(200)', @ModuleFilter = @ModuleFilter;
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
EXEC dbo.uspPerfTempDb N'AdventureWorks2017'
EXEC dbo.uspPerfTempDb N'AdventureWorks2017', N'DRILL'
*/
