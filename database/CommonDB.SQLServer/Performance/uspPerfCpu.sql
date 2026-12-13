-- [Performance] 02 CPU / 스케줄러
--   "CPU 가 모자란가, 아니면 CPU 를 낭비하고 있는가" 를 가른다.
--   [수집]  A~F   : CPU 사용률 이력 / 스케줄러 큐 / signal wait / DB별 CPU / 워커 / 스핀락
--   [DRILL] D1~D5 : 총 CPU 상위 쿼리 / 현재 요청 / 병렬 계획 / 컴파일 비율 / SP 별 CPU
--   판독 기준
--     runnable_tasks_count 가 지속적으로 > 0      → CPU 부족 또는 스케줄러 편중
--     signal_wait_pct > 20~25%                     → CPU 압박
--     compile 이 batch 의 10% 초과                 → 계획 재사용 실패가 CPU 를 태우는 중
--   ※ [D3] 은 캐시된 계획 전체의 XML 을 훑으므로 계획 수가 많으면 수십 초 걸린다. 피크 중에는 피할 것.
CREATE PROCEDURE [dbo].[uspPerfCpu]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB). [D5] 대상
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
	@ProcFilter		NVARCHAR(200)	= NULL		-- [D5] SP 이름 패턴 (예: N'usp_Order%'). NULL = CPU 상위 25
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

	BEGIN TRY
		PRINT N'===== [02] CPU / 스케줄러 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 최근 CPU 사용률 이력 (링버퍼, 1분 간격 최대 256분)
		      sql_cpu 와 other_cpu 로 "SQL 이 쓰는 CPU" 와 "같은 장비의 다른 프로세스" 를 분리한다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 최근 CPU 사용률 이력 (분 단위) ===';
			DECLARE @TsNow BIGINT = (SELECT cpu_ticks / (cpu_ticks / ms_ticks) FROM sys.dm_os_sys_info);

			SELECT TOP (60)
					[section]		= N'A',
					sample_time		= DATEADD(MS, -1 * (@TsNow - x.timestamp), GETDATE()),
					sql_cpu_pct		= x.SQLProcessUtilization,
					other_cpu_pct	= 100 - x.SystemIdle - x.SQLProcessUtilization,
					idle_pct		= x.SystemIdle
			FROM (
				SELECT	r.timestamp,
						SQLProcessUtilization	= rec.value('(./Record/SchedulerMonitorEvent/SystemHealth/ProcessUtilization)[1]', 'int'),
						SystemIdle				= rec.value('(./Record/SchedulerMonitorEvent/SystemHealth/SystemIdle)[1]', 'int')
				FROM (
					SELECT	timestamp, rec = CONVERT(XML, record)
					FROM	sys.dm_os_ring_buffers
					WHERE	ring_buffer_type = N'RING_BUFFER_SCHEDULER_MONITOR'
					AND		record LIKE N'%<SystemHealth>%'
				) AS r
			) AS x
			ORDER BY x.timestamp DESC;
		END

		/*==========================================================================================
		  [B] 스케줄러별 큐 상태 - 지금 이 순간의 CPU 압박
		      runnable_tasks_count : CPU 를 기다리며 줄 서 있는 작업 수 (0 이 정상)
		      work_queue_count     : 워커 스레드가 없어 대기 중인 작업 (워커 고갈 신호)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] 스케줄러 큐 상태 ===';
			SELECT	[section] = N'B',
					s.scheduler_id, s.parent_node_id, s.status,
					s.current_tasks_count, s.runnable_tasks_count, s.work_queue_count,
					s.pending_disk_io_count, s.active_workers_count, s.load_factor,
					s.yield_count
			FROM	sys.dm_os_schedulers AS s
			WHERE	s.scheduler_id < 1048576			-- 사용자 스케줄러만 (DAC/내부 제외)
			ORDER BY s.runnable_tasks_count DESC, s.scheduler_id;

			PRINT N'--- [B-2] 스케줄러 요약 ---';
			SELECT	[section]			= N'B-2',
					schedulers			= COUNT(*),
					total_runnable		= SUM(s.runnable_tasks_count),
					max_runnable		= MAX(s.runnable_tasks_count),
					total_workqueue		= SUM(s.work_queue_count),
					total_pending_io	= SUM(s.pending_disk_io_count),
					verdict				= CASE WHEN SUM(s.runnable_tasks_count) > COUNT(*) THEN N'!! CPU 압박 (대기 중인 작업 > 스케줄러 수)'
											   WHEN SUM(s.work_queue_count) > 0           THEN N'!! 워커 스레드 고갈 의심'
											   ELSE N'OK' END
			FROM	sys.dm_os_schedulers AS s
			WHERE	s.scheduler_id < 1048576;
		END

		/*==========================================================================================
		  [C] Signal Wait 비율 (누적) - 20~25% 를 넘으면 자원 대기가 아니라 CPU 자체가 병목이다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] Signal Wait 비율 (누적) ===';
			SELECT	[section]			= N'C',
					total_wait_sec		= CAST(SUM(ws.wait_time_ms) / 1000.0 AS DECIMAL(18,1)),
					signal_wait_sec		= CAST(SUM(ws.signal_wait_time_ms) / 1000.0 AS DECIMAL(18,1)),
					signal_wait_pct		= CAST(100.0 * SUM(ws.signal_wait_time_ms) / NULLIF(SUM(ws.wait_time_ms), 0) AS DECIMAL(5,2)),
					resource_wait_pct	= CAST(100.0 * (SUM(ws.wait_time_ms) - SUM(ws.signal_wait_time_ms)) / NULLIF(SUM(ws.wait_time_ms), 0) AS DECIMAL(5,2))
			FROM	sys.dm_os_wait_stats AS ws
			WHERE	ws.wait_type COLLATE DATABASE_DEFAULT NOT IN (SELECT wait_type FROM dbo.ufnPerfIgnoredWaitTypes());
		END

		/*==========================================================================================
		  [D] DB별 CPU 점유 - 계획 캐시 기준 누적 근사치
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] DB별 CPU 점유 (계획 캐시 기준) ===';
			;WITH db_cpu AS (
				SELECT	db_id	= CONVERT(INT, pa.value),
						cpu_ms	= SUM(qs.total_worker_time) / 1000
				FROM	sys.dm_exec_query_stats AS qs
				CROSS APPLY sys.dm_exec_plan_attributes(qs.plan_handle) AS pa
				WHERE	pa.attribute = N'dbid'
				GROUP BY CONVERT(INT, pa.value)
			)
			SELECT	[section]	= N'D',
					db_name		= CASE WHEN c.db_id BETWEEN 1 AND 32766 THEN DB_NAME(c.db_id) ELSE N'(ResourceDB/Adhoc)' END,
					cpu_sec		= CAST(c.cpu_ms / 1000.0 AS DECIMAL(18,1)),
					cpu_pct		= CAST(100.0 * c.cpu_ms / NULLIF(SUM(c.cpu_ms) OVER (), 0) AS DECIMAL(5,2))
			FROM	db_cpu AS c
			ORDER BY c.cpu_ms DESC;
		END

		/*==========================================================================================
		  [E] 워커 스레드 / 태스크 현황 - 고갈되면 새 요청이 THREADPOOL 로 대기한다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] 워커 / 태스크 ===';
			DECLARE @MaxWorkers INT = (SELECT max_workers_count FROM sys.dm_os_sys_info);

			SELECT	[section]		= N'E',
					max_workers		= @MaxWorkers,
					total_workers	= SUM(s.current_workers_count),
					active_workers	= SUM(s.active_workers_count),
					current_tasks	= SUM(s.current_tasks_count),
					worker_used_pct	= CAST(100.0 * SUM(s.current_workers_count) / NULLIF(@MaxWorkers, 0) AS DECIMAL(5,2))
			FROM	sys.dm_os_schedulers AS s
			WHERE	s.scheduler_id < 1048576;
		END

		/*==========================================================================================
		  [F] 스핀락 상위 - 초고빈도 OLTP 에서만 드러나는 CPU 낭비
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'F') = 1
		BEGIN
			PRINT N'=== [F] 스핀락 상위 10 ===';
			SELECT TOP (10)
					[section] = N'F',
					sl.name, sl.collisions, sl.spins, sl.spins_per_collision,
					sl.sleep_time, sl.backoffs
			FROM	sys.dm_os_spinlock_stats AS sl
			WHERE	sl.collisions > 0
			ORDER BY sl.spins DESC;
		END

		/*==========================================================================================
		  [D1] 총 CPU 상위 쿼리 (누적) - "싸지만 수천 번" 이 범인인 경우가 많아 exec_count 와 avg 를 같이 본다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			PRINT N'=== [D1] DRILL: 총 CPU 상위 25 쿼리 ===';
			SELECT TOP (25)
					[section]		= N'D1',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					db_name			= DB_NAME(st.dbid),
					exec_count		= qs.execution_count,
					total_cpu_sec	= CAST(qs.total_worker_time / 1000000.0 AS DECIMAL(18,1)),
					avg_cpu_ms		= CAST(qs.total_worker_time / 1000.0 / qs.execution_count AS DECIMAL(18,2)),
					avg_elapsed_ms	= CAST(qs.total_elapsed_time / 1000.0 / qs.execution_count AS DECIMAL(18,2)),
					avg_logical_rd	= qs.total_logical_reads / qs.execution_count,
					avg_rows		= qs.total_rows / qs.execution_count,
					max_dop			= qs.max_dop,
					cpu_pct_of_top	= CAST(100.0 * qs.total_worker_time / NULLIF(SUM(qs.total_worker_time) OVER (), 0) AS DECIMAL(5,2)),
					last_exec		= qs.last_execution_time,
					stmt			= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
										  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1),
					plan_handle		= qs.plan_handle,
					query_hash		= qs.query_hash
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			ORDER BY qs.total_worker_time DESC;
		END

		/*==========================================================================================
		  [D2] 지금 CPU 를 쓰고 있는 요청 - 순간 스냅샷 (피크 중 반복 실행)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 현재 실행 중 요청 (CPU 순) ===';
			SELECT TOP (30)
					[section]		= N'D2',
					r.session_id, r.status, r.command,
					proc_name		= OBJECT_NAME(st.objectid, st.dbid),
					cpu_ms			= r.cpu_time,
					elapsed_ms		= r.total_elapsed_time,
					r.logical_reads, r.reads, r.writes,
					r.wait_type, r.wait_time, r.blocking_session_id,
					r.open_transaction_count,
					dop				= r.dop,
					r.granted_query_memory,
					host			= s.host_name,
					program			= s.program_name,
					login			= s.login_name,
					stmt			= SUBSTRING(st.text, r.statement_start_offset / 2 + 1,
										  (CASE WHEN r.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE r.statement_end_offset END - r.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_requests AS r
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = r.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	r.session_id <> @@SPID
			AND		s.is_user_process = 1
			ORDER BY r.cpu_time DESC;
		END

		/*==========================================================================================
		  [D3] 병렬 실행 계획 - 짧은 OLTP 문장이 병렬로 돌면 CXPACKET 과 워커 낭비가 같이 생긴다.
		       ※ 무거움. 캐시된 계획 전체의 XML 을 훑는다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: 캐시된 병렬 계획 (사용 횟수 순) ===';
			;WITH XMLNAMESPACES (DEFAULT 'http://schemas.microsoft.com/sqlserver/2004/07/showplan')
			SELECT TOP (20)
					[section]	= N'D3',
					proc_name	= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					db_name		= DB_NAME(st.dbid),
					cp.usecounts,
					size_mb		= CAST(cp.size_in_bytes / 1048576.0 AS DECIMAL(10,2)),
					cp.cacheobjtype, cp.objtype,
					stmt_sample	= SUBSTRING(st.text, 1, 300)
			FROM	sys.dm_exec_cached_plans AS cp
			CROSS APPLY sys.dm_exec_query_plan(cp.plan_handle) AS qp
			CROSS APPLY sys.dm_exec_sql_text(cp.plan_handle) AS st
			WHERE	qp.query_plan.exist('//RelOp[@Parallel="1"]') = 1
			AND		cp.cacheobjtype = N'Compiled Plan'
			ORDER BY cp.usecounts DESC;
		END

		/*==========================================================================================
		  [D4] 컴파일 / 재컴파일이 CPU 를 먹는가 (인스턴스 시작 이후 누적)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 컴파일 / 재컴파일 비율 ===';
			DECLARE @Batch BIGINT, @Compile BIGINT, @Recompile BIGINT;
			SELECT	@Batch		= (SELECT TOP (1) cntr_value FROM sys.dm_os_performance_counters
								   WHERE object_name LIKE N'%SQL Statistics%' AND RTRIM(counter_name) = N'Batch Requests/sec'),
					@Compile	= (SELECT TOP (1) cntr_value FROM sys.dm_os_performance_counters
								   WHERE object_name LIKE N'%SQL Statistics%' AND RTRIM(counter_name) = N'SQL Compilations/sec'),
					@Recompile	= (SELECT TOP (1) cntr_value FROM sys.dm_os_performance_counters
								   WHERE object_name LIKE N'%SQL Statistics%' AND RTRIM(counter_name) = N'SQL Re-Compilations/sec');

			SELECT	[section]		= N'D4',
					batch_requests	= @Batch,
					compilations	= @Compile,
					recompilations	= @Recompile,
					compile_pct		= CAST(100.0 * @Compile / NULLIF(@Batch, 0) AS DECIMAL(9,2)),
					verdict			= CASE WHEN 100.0 * @Compile / NULLIF(@Batch, 0) > 10
										   THEN N'!! 컴파일 과다 → uspPerfQueryPlan [D5] 계획 캐시 오염 확인'
										   ELSE N'OK' END;

			PRINT N'--- [D4-2] 재컴파일 상위 문장 ---';
			SELECT TOP (20)
					[section]		= N'D4-2',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					qs.plan_generation_num,
					qs.execution_count,
					recompile_ratio	= CAST(1.0 * qs.plan_generation_num / NULLIF(qs.execution_count, 0) AS DECIMAL(10,4)),
					total_cpu_sec	= CAST(qs.total_worker_time / 1000000.0 AS DECIMAL(18,1)),
					stmt			= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
										  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			WHERE	qs.plan_generation_num > 1
			ORDER BY qs.plan_generation_num DESC;
		END

		/*==========================================================================================
		  [D5] 관심 SP 만 따로 - 호출당 CPU. @ProcFilter 가 NULL 이면 대상 DB 의 CPU 상위 25개.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: SP 별 CPU ===';
			SELECT	TOP (25)
					[section]		= N'D5',
					proc_name		= OBJECT_NAME(ps.object_id, ps.database_id),
					ps.execution_count,
					total_cpu_sec	= CAST(ps.total_worker_time / 1000000.0 AS DECIMAL(18,2)),
					avg_cpu_ms		= CAST(ps.total_worker_time / 1000.0 / NULLIF(ps.execution_count, 0) AS DECIMAL(18,3)),
					avg_elapsed_ms	= CAST(ps.total_elapsed_time / 1000.0 / NULLIF(ps.execution_count, 0) AS DECIMAL(18,3)),
					max_elapsed_ms	= CAST(ps.max_elapsed_time / 1000.0 AS DECIMAL(18,3)),
					avg_logical_rd	= ps.total_logical_reads / NULLIF(ps.execution_count, 0),
					avg_phys_rd		= ps.total_physical_reads / NULLIF(ps.execution_count, 0),
					avg_writes		= ps.total_logical_writes / NULLIF(ps.execution_count, 0),
					cached_since	= ps.cached_time,
					ps.last_execution_time
			FROM	sys.dm_exec_procedure_stats AS ps
			WHERE	ps.database_id = @DbId
			AND		(@ProcFilter IS NULL OR OBJECT_NAME(ps.object_id, ps.database_id) LIKE @ProcFilter)
			ORDER BY ps.total_worker_time DESC;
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
EXEC dbo.uspPerfCpu N'AdventureWorks2017'
EXEC dbo.uspPerfCpu N'AdventureWorks2017', N'D1,D2,D4,D5'
EXEC dbo.uspPerfCpu N'AdventureWorks2017', N'D5', @ProcFilter = N'usp%'
*/
