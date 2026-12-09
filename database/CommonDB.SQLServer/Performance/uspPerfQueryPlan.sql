-- [Performance] 07 쿼리 / 프로시저 / 실행계획
--   "어떤 문장이 자원을 쓰는가, 계획은 옳은가". 총합(total)과 호출당(avg)을 항상 같이 본다.
--   [수집]  A~E   : SP 실행통계 / 쿼리 상위(경과·호출당·실행수·쓰기) / 계획 캐시 / Query Store 상위 / 처리량
--   [DRILL] D1~D7 : SP 문장 분해 / 계획 경고 / 파라미터 스니핑 / QS 회귀 / 캐시 오염 / 강제 계획 / 안티패턴
--   ※ 계획 캐시 기반 통계는 재시작/캐시 축출 시 사라진다. 피크 직후에 돌릴 것.
--   ※ [D2] 는 계획 XML 을 파싱한다 (상위 200개). 라이브 피크에는 주의.
CREATE PROCEDURE [dbo].[uspPerfQueryPlan]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB)
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
	@Proc			NVARCHAR(300)	= NULL,		-- [D1] 대상 SP (예: N'dbo.uspGetOrder'). NULL = 경과시간 1위 SP 자동
	@ModuleFilter	NVARCHAR(200)	= NULL,		-- [D7] 모듈 이름 패턴. NULL = 전체
	@QsHoursBack	INT				= 2			-- [D] Query Store 상위를 볼 최근 시간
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

	DECLARE @ExecInDB	NVARCHAR(300) = QUOTENAME(@DatabaseName) + N'.sys.sp_executesql',
			@Sql		NVARCHAR(MAX),
			@IsQsOn		BIT = (SELECT is_query_store_on FROM sys.databases WHERE database_id = DB_ID(@DatabaseName));

	BEGIN TRY
		PRINT N'===== [07] 쿼리/계획 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 프로시저 실행 통계 - 대상 DB 전체 상위. "예상 못 한 SP" 를 찾는 것이 목적이다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] SP 실행 통계 상위 30 (총 경과시간 순) ===';
			SELECT TOP (30)
					[section]			= N'A',
					proc_name			= OBJECT_NAME(ps.object_id, ps.database_id),
					ps.execution_count,
					exec_per_min		= CAST(1.0 * ps.execution_count / NULLIF(DATEDIFF(MINUTE, ps.cached_time, GETDATE()), 0) AS DECIMAL(12,1)),
					total_elapsed_sec	= CAST(ps.total_elapsed_time / 1000000.0 AS DECIMAL(18,2)),
					avg_elapsed_ms		= CAST(ps.total_elapsed_time / 1000.0 / NULLIF(ps.execution_count, 0) AS DECIMAL(18,3)),
					max_elapsed_ms		= CAST(ps.max_elapsed_time / 1000.0 AS DECIMAL(18,3)),
					min_elapsed_ms		= CAST(ps.min_elapsed_time / 1000.0 AS DECIMAL(18,3)),
					avg_cpu_ms			= CAST(ps.total_worker_time / 1000.0 / NULLIF(ps.execution_count, 0) AS DECIMAL(18,3)),
					avg_logical_rd		= ps.total_logical_reads / NULLIF(ps.execution_count, 0),
					avg_phys_rd			= ps.total_physical_reads / NULLIF(ps.execution_count, 0),
					avg_writes			= ps.total_logical_writes / NULLIF(ps.execution_count, 0),
					elapsed_pct			= CAST(100.0 * ps.total_elapsed_time / NULLIF(SUM(ps.total_elapsed_time) OVER (), 0) AS DECIMAL(5,2)),
					cached_time			= ps.cached_time,
					ps.last_execution_time
			FROM	sys.dm_exec_procedure_stats AS ps
			WHERE	ps.database_id = @DbId
			ORDER BY ps.total_elapsed_time DESC;
		END

		/*==========================================================================================
		  [B] 쿼리(문장) 단위 상위 - 4가지 관점. 같은 문장이 네 목록에 모두 나오면 최우선 대상이다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B-1] 총 경과시간 상위 20 ===';
			SELECT TOP (20)
					[section]			= N'B-1',
					proc_name			= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					db_name				= DB_NAME(st.dbid),
					qs.execution_count,
					total_elapsed_sec	= CAST(qs.total_elapsed_time / 1000000.0 AS DECIMAL(18,2)),
					avg_elapsed_ms		= CAST(qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					max_elapsed_ms		= CAST(qs.max_elapsed_time / 1000.0 AS DECIMAL(18,3)),
					avg_cpu_ms			= CAST(qs.total_worker_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					wait_ms_avg			= CAST((qs.total_elapsed_time - qs.total_worker_time) / 1000.0
											   / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),	-- 경과-CPU = 대기 성분
					avg_logical_rd		= qs.total_logical_reads / NULLIF(qs.execution_count, 0),
					avg_rows			= qs.total_rows / NULLIF(qs.execution_count, 0),
					qs.query_hash, qs.query_plan_hash,
					stmt				= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
											  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
													ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			ORDER BY qs.total_elapsed_time DESC;

			PRINT N'=== [B-2] 호출당 경과시간 상위 20 (100회 이상 실행된 것만) ===';
			SELECT TOP (20)
					[section]		= N'B-2',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					qs.execution_count,
					avg_elapsed_ms	= CAST(qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					max_elapsed_ms	= CAST(qs.max_elapsed_time / 1000.0 AS DECIMAL(18,3)),
					min_elapsed_ms	= CAST(qs.min_elapsed_time / 1000.0 AS DECIMAL(18,3)),
					-- max/avg 비율이 크면 같은 문장이 상황에 따라 크게 흔들린다 (스니핑/블로킹 의심)
					volatility		= CAST(1.0 * qs.max_elapsed_time
										   / NULLIF(qs.total_elapsed_time / NULLIF(qs.execution_count, 0), 0) AS DECIMAL(12,1)),
					avg_cpu_ms		= CAST(qs.total_worker_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					avg_logical_rd	= qs.total_logical_reads / NULLIF(qs.execution_count, 0),
					stmt			= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
										  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			WHERE	qs.execution_count >= 100
			ORDER BY qs.total_elapsed_time / NULLIF(qs.execution_count, 0) DESC;

			PRINT N'=== [B-3] 실행 횟수 상위 20 (초당 몇 번 도는가) ===';
			SELECT TOP (20)
					[section]		= N'B-3',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					qs.execution_count,
					exec_per_sec	= CAST(1.0 * qs.execution_count / NULLIF(DATEDIFF(SECOND, qs.creation_time, GETDATE()), 0) AS DECIMAL(12,2)),
					avg_elapsed_ms	= CAST(qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					avg_cpu_ms		= CAST(qs.total_worker_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					avg_logical_rd	= qs.total_logical_reads / NULLIF(qs.execution_count, 0),
					total_cpu_sec	= CAST(qs.total_worker_time / 1000000.0 AS DECIMAL(18,2)),
					creation_time	= qs.creation_time,
					stmt			= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
										  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			ORDER BY qs.execution_count DESC;

			PRINT N'=== [B-4] 쓰기(로그 발생) 상위 20 ===';
			SELECT TOP (20)
					[section]		= N'B-4',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					qs.execution_count,
					total_writes	= qs.total_logical_writes,
					avg_writes		= qs.total_logical_writes / NULLIF(qs.execution_count, 0),
					avg_elapsed_ms	= CAST(qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					avg_rows		= qs.total_rows / NULLIF(qs.execution_count, 0),
					stmt			= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
										  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			WHERE	qs.total_logical_writes > 0
			ORDER BY qs.total_logical_writes DESC;
		END

		/*==========================================================================================
		  [C] 계획 캐시 요약 - 재사용이 되고 있는가
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] 계획 캐시 요약 ===';
			SELECT	[section]		= N'C',
					cp.objtype,
					cp.cacheobjtype,
					plans			= COUNT_BIG(*),
					cache_mb		= CAST(SUM(CAST(cp.size_in_bytes AS BIGINT)) / 1048576.0 AS DECIMAL(12,1)),
					total_uses		= SUM(CONVERT(BIGINT, cp.usecounts)),
					single_use		= SUM(CASE WHEN cp.usecounts = 1 THEN 1 ELSE 0 END),
					single_use_pct	= CAST(100.0 * SUM(CASE WHEN cp.usecounts = 1 THEN 1 ELSE 0 END) / NULLIF(COUNT_BIG(*), 0) AS DECIMAL(5,2))
			FROM	sys.dm_exec_cached_plans AS cp
			GROUP BY cp.objtype, cp.cacheobjtype
			ORDER BY SUM(CAST(cp.size_in_bytes AS BIGINT)) DESC;
		END

		/*==========================================================================================
		  [D] Query Store 상위 - 계획 캐시가 비어도 살아남는 이력 (Query Store 가 꺼져 있으면 건너뜀)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] Query Store 상위 (최근 ' + CAST(@QsHoursBack AS NVARCHAR(10)) + N'시간) ===';
			IF @IsQsOn = 1
			BEGIN
				SET @Sql = N'
				SELECT TOP (25)
						[section]		= N''D'',
						proc_name		= ISNULL(OBJECT_NAME(q.object_id), N''(adhoc)''),
						query_id		= q.query_id,
						plan_id			= p.plan_id,
						exec_count		= SUM(rs.count_executions),
						avg_duration_ms	= CAST(SUM(rs.avg_duration * rs.count_executions)
											   / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS DECIMAL(18,3)),
						max_duration_ms	= CAST(MAX(rs.max_duration) / 1000.0 AS DECIMAL(18,3)),
						avg_cpu_ms		= CAST(SUM(rs.avg_cpu_time * rs.count_executions)
											   / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS DECIMAL(18,3)),
						avg_logical_rd	= CAST(SUM(rs.avg_logical_io_reads * rs.count_executions)
											   / NULLIF(SUM(rs.count_executions), 0) AS DECIMAL(18,1)),
						avg_rowcount	= CAST(SUM(rs.avg_rowcount * rs.count_executions)
											   / NULLIF(SUM(rs.count_executions), 0) AS DECIMAL(18,1)),
						avg_tempdb_kb	= CAST(SUM(rs.avg_tempdb_space_used * rs.count_executions)
											   / NULLIF(SUM(rs.count_executions), 0) * 8 AS DECIMAL(18,1)),
						total_dur_sec	= CAST(SUM(rs.avg_duration * rs.count_executions) / 1000000.0 AS DECIMAL(18,2)),
						forced			= MAX(CAST(p.is_forced_plan AS INT)),
						stmt			= SUBSTRING(qt.query_sql_text, 1, 500)
				FROM	sys.query_store_runtime_stats AS rs
				JOIN	sys.query_store_plan AS p ON p.plan_id = rs.plan_id
				JOIN	sys.query_store_query AS q ON q.query_id = p.query_id
				JOIN	sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
				JOIN	sys.query_store_runtime_stats_interval AS rsi ON rsi.runtime_stats_interval_id = rs.runtime_stats_interval_id
				WHERE	rsi.start_time > DATEADD(HOUR, -@HoursBack, SYSDATETIMEOFFSET())
				GROUP BY q.object_id, q.query_id, p.plan_id, qt.query_sql_text
				ORDER BY SUM(rs.avg_duration * rs.count_executions) DESC;';
				EXEC @ExecInDB @Sql, N'@HoursBack INT', @HoursBack = @QsHoursBack;
			END
			ELSE
				PRINT N'  (Query Store 비활성 - 건너뜀)';
		END

		/*==========================================================================================
		  [E] 처리량 카운터 (누적) - 구간 비율은 uspPerfSnapshotDelta 로 계산
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] 처리량 카운터 (누적) ===';
			SELECT	[section]		= N'E',
					counter_name	= RTRIM(counter_name),
					instance		= RTRIM(instance_name),
					cntr_value
			FROM	sys.dm_os_performance_counters
			WHERE	counter_name IN (N'Batch Requests/sec', N'SQL Compilations/sec', N'SQL Re-Compilations/sec',
									 N'Transactions/sec', N'Write Transactions/sec', N'Forwarded Records/sec',
									 N'Table Lock Escalations/sec', N'Safe Auto-Params/sec', N'Failed Auto-Params/sec')
			AND		(RTRIM(instance_name) IN (N'', N'_Total') OR RTRIM(instance_name) = @DatabaseName)
			ORDER BY counter_name;
		END

		/*==========================================================================================
		  [D1] 지정한 SP 를 문장 단위로 분해 - SP 안의 어느 줄이 비싼지 특정한다.
		       자동 선정은 query_stats(문장 단위) 기준이다 (procedure_stats 1위는 문장이 캐시에서 빠졌을 수 있다).
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			PRINT N'=== [D1] DRILL: SP 내부 문장별 비용 ===';
			DECLARE @ProcId INT = NULL;

			IF @Proc IS NULL
				SELECT TOP (1) @ProcId = st.objectid
				FROM	sys.dm_exec_query_stats AS qs
				CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
				WHERE	st.dbid = @DbId
				AND		st.objectid IS NOT NULL
				GROUP BY st.objectid
				ORDER BY SUM(qs.total_elapsed_time) DESC;
			ELSE
				SET @ProcId = OBJECT_ID(QUOTENAME(@DatabaseName) + N'.'
										+ ISNULL(QUOTENAME(PARSENAME(@Proc, 2)), N'') + N'.'
										+ QUOTENAME(PARSENAME(@Proc, 1)));

			SET @Proc = QUOTENAME(OBJECT_SCHEMA_NAME(@ProcId, @DbId)) + N'.' + QUOTENAME(OBJECT_NAME(@ProcId, @DbId));
			PRINT N'  대상 SP = ' + ISNULL(@Proc, N'(실행 통계 없음 / 찾을 수 없음)');

			SELECT	[section]			= N'D1',
					proc_name			= @Proc,
					stmt_offset			= qs.statement_start_offset / 2 + 1,
					qs.execution_count,
					total_elapsed_sec	= CAST(qs.total_elapsed_time / 1000000.0 AS DECIMAL(18,2)),
					avg_elapsed_ms		= CAST(qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					max_elapsed_ms		= CAST(qs.max_elapsed_time / 1000.0 AS DECIMAL(18,3)),
					avg_cpu_ms			= CAST(qs.total_worker_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					avg_logical_rd		= qs.total_logical_reads / NULLIF(qs.execution_count, 0),
					avg_writes			= qs.total_logical_writes / NULLIF(qs.execution_count, 0),
					avg_rows			= qs.total_rows / NULLIF(qs.execution_count, 0),
					avg_spills			= qs.total_spills / NULLIF(qs.execution_count, 0),
					elapsed_pct			= CAST(100.0 * qs.total_elapsed_time / NULLIF(SUM(qs.total_elapsed_time) OVER (), 0) AS DECIMAL(5,2)),
					stmt				= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
											  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
													ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1),
					query_plan			= qp.query_plan
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			OUTER APPLY sys.dm_exec_query_plan(qs.plan_handle) AS qp
			WHERE	st.objectid = @ProcId
			AND		st.dbid = @DbId
			ORDER BY qs.total_elapsed_time DESC;
		END

		/*==========================================================================================
		  [D2] 실행계획 경고 스캔 - 암시적 변환 / 스필 / 누락 인덱스 / Key Lookup / Scan (경과시간 상위 200)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 실행계획 경고 스캔 ===';
			;WITH XMLNAMESPACES (DEFAULT 'http://schemas.microsoft.com/sqlserver/2004/07/showplan')
			, plans AS (
				SELECT TOP (200)
						qs.plan_handle, qs.sql_handle, qs.statement_start_offset, qs.statement_end_offset,
						qs.execution_count, qs.total_elapsed_time, qs.total_worker_time, qs.total_logical_reads
				FROM	sys.dm_exec_query_stats AS qs
				ORDER BY qs.total_elapsed_time DESC
			)
			SELECT	[section]			= N'D2',
					proc_name			= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					p.execution_count,
					avg_elapsed_ms		= CAST(p.total_elapsed_time / 1000.0 / NULLIF(p.execution_count, 0) AS DECIMAL(18,3)),
					avg_logical_rd		= p.total_logical_reads / NULLIF(p.execution_count, 0),
					implicit_convert	= qp.query_plan.exist('//Warnings/PlanAffectingConvert[@ConvertIssue="Seek Plan"]'),
					any_convert_warn	= qp.query_plan.exist('//Warnings/PlanAffectingConvert'),
					spill_warning		= qp.query_plan.exist('//Warnings/SpillToTempDb'),
					no_join_predicate	= qp.query_plan.exist('//Warnings/@NoJoinPredicate[.="1"]'),
					missing_index		= qp.query_plan.exist('//MissingIndexes'),
					has_clustered_scan	= qp.query_plan.exist('//RelOp[@PhysicalOp="Clustered Index Scan"]'),
					has_table_scan		= qp.query_plan.exist('//RelOp[@PhysicalOp="Table Scan"]'),
					has_index_scan		= qp.query_plan.exist('//RelOp[@PhysicalOp="Index Scan"]'),
					has_key_lookup		= qp.query_plan.exist('//RelOp[@PhysicalOp="Key Lookup"]'),
					has_rid_lookup		= qp.query_plan.exist('//RelOp[@PhysicalOp="RID Lookup"]'),
					has_sort			= qp.query_plan.exist('//RelOp[@PhysicalOp="Sort"]'),
					has_hash_match		= qp.query_plan.exist('//RelOp[@PhysicalOp="Hash Match"]'),
					is_parallel			= qp.query_plan.exist('//RelOp[@Parallel="1"]'),
					udf_in_plan			= qp.query_plan.exist('//UserDefinedFunction'),
					stmt				= SUBSTRING(st.text, p.statement_start_offset / 2 + 1,
											  (CASE WHEN p.statement_end_offset = -1 THEN DATALENGTH(st.text)
													ELSE p.statement_end_offset END - p.statement_start_offset) / 2 + 1),
					query_plan			= qp.query_plan
			FROM	plans AS p
			CROSS APPLY sys.dm_exec_sql_text(p.sql_handle) AS st
			CROSS APPLY sys.dm_exec_query_plan(p.plan_handle) AS qp
			WHERE	qp.query_plan IS NOT NULL
			AND		(qp.query_plan.exist('//Warnings') = 1
				  OR qp.query_plan.exist('//RelOp[@PhysicalOp="Key Lookup"]') = 1
				  OR qp.query_plan.exist('//RelOp[@PhysicalOp="Table Scan"]') = 1
				  OR qp.query_plan.exist('//RelOp[@PhysicalOp="Clustered Index Scan"]') = 1
				  OR qp.query_plan.exist('//MissingIndexes') = 1)
			ORDER BY p.total_elapsed_time DESC;
		END

		/*==========================================================================================
		  [D3] 파라미터 스니핑 의심 - 같은 query_hash 에 계획이 여러 개. spread_ratio(최대/최소 평균시간)가 크면 의심
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: 파라미터 스니핑 의심 (계획 다중) ===';
			SELECT	[section]		= N'D3',
					qs.query_hash,
					plan_count		= COUNT(DISTINCT qs.query_plan_hash),
					total_exec		= SUM(qs.execution_count),
					min_avg_ms		= CAST(MIN(qs.total_elapsed_time / NULLIF(qs.execution_count, 0)) / 1000.0 AS DECIMAL(18,3)),
					max_avg_ms		= CAST(MAX(qs.total_elapsed_time / NULLIF(qs.execution_count, 0)) / 1000.0 AS DECIMAL(18,3)),
					spread_ratio	= CAST(1.0 * MAX(qs.total_elapsed_time / NULLIF(qs.execution_count, 0))
										   / NULLIF(MIN(qs.total_elapsed_time / NULLIF(qs.execution_count, 0)), 0) AS DECIMAL(18,1)),
					min_logical_rd	= MIN(qs.total_logical_reads / NULLIF(qs.execution_count, 0)),
					max_logical_rd	= MAX(qs.total_logical_reads / NULLIF(qs.execution_count, 0)),
					proc_name		= MAX(ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)')),
					stmt			= MAX(SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
										  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1))
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			GROUP BY qs.query_hash
			HAVING	COUNT(DISTINCT qs.query_plan_hash) > 1
			AND		SUM(qs.execution_count) > 10
			ORDER BY COUNT(DISTINCT qs.query_plan_hash) DESC, SUM(qs.execution_count) DESC;

			PRINT N'--- [D3-2] 캐시된 계획의 컴파일 파라미터 값 (스니핑된 값 확인, 대상 DB) ---';
			;WITH XMLNAMESPACES (DEFAULT 'http://schemas.microsoft.com/sqlserver/2004/07/showplan')
			SELECT TOP (20)
					[section]		= N'D3-2',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					param_name		= pp.value('@Column', 'nvarchar(128)'),
					compiled_val	= pp.value('@ParameterCompiledValue', 'nvarchar(200)'),
					runtime_val		= pp.value('@ParameterRuntimeValue', 'nvarchar(200)'),
					qs.execution_count,
					avg_elapsed_ms	= CAST(qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					creation_time	= qs.creation_time
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			CROSS APPLY sys.dm_exec_query_plan(qs.plan_handle) AS qp
			CROSS APPLY qp.query_plan.nodes('//ParameterList/ColumnReference') AS n(pp)
			WHERE	st.dbid = @DbId
			AND		pp.value('@ParameterCompiledValue', 'nvarchar(200)') IS NOT NULL
			ORDER BY qs.total_elapsed_time DESC;
		END

		/*==========================================================================================
		  [D4] Query Store 성능 회귀 - 같은 쿼리가 계획이 바뀌면서 느려진 경우 (최근 3일)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: Query Store 계획 회귀 ===';
			IF @IsQsOn = 1
			BEGIN
				SET @Sql = N'
				;WITH per_plan AS (
					SELECT	q.query_id, p.plan_id,
							proc_name	= ISNULL(OBJECT_NAME(q.object_id), N''(adhoc)''),
							execs		= SUM(rs.count_executions),
							avg_dur_ms	= SUM(rs.avg_duration * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) / 1000.0,
							first_seen	= MIN(rsi.start_time),
							last_seen	= MAX(rsi.end_time),
							is_forced	= MAX(CAST(p.is_forced_plan AS INT))
					FROM	sys.query_store_runtime_stats AS rs
					JOIN	sys.query_store_runtime_stats_interval AS rsi ON rsi.runtime_stats_interval_id = rs.runtime_stats_interval_id
					JOIN	sys.query_store_plan AS p ON p.plan_id = rs.plan_id
					JOIN	sys.query_store_query AS q ON q.query_id = p.query_id
					WHERE	rsi.start_time > DATEADD(DAY, -3, SYSDATETIMEOFFSET())
					GROUP BY q.query_id, p.plan_id, q.object_id
				)
				SELECT	[section]		= N''D4'',
						a.query_id,
						a.proc_name,
						plans			= COUNT(*) OVER (PARTITION BY a.query_id),
						a.plan_id,
						a.execs,
						avg_dur_ms		= CAST(a.avg_dur_ms AS DECIMAL(18,3)),
						best_plan_ms	= CAST(MIN(a.avg_dur_ms) OVER (PARTITION BY a.query_id) AS DECIMAL(18,3)),
						regress_ratio	= CAST(a.avg_dur_ms / NULLIF(MIN(a.avg_dur_ms) OVER (PARTITION BY a.query_id), 0) AS DECIMAL(18,2)),
						a.first_seen, a.last_seen, a.is_forced,
						stmt			= SUBSTRING(qt.query_sql_text, 1, 400)
				FROM	per_plan AS a
				JOIN	sys.query_store_query AS q ON q.query_id = a.query_id
				JOIN	sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
				WHERE	a.query_id IN (SELECT query_id FROM per_plan GROUP BY query_id HAVING COUNT(*) > 1)
				ORDER BY a.query_id, a.avg_dur_ms DESC;';
				EXEC @ExecInDB @Sql;

				PRINT N'--- [D4-2] Query Store 대기 분류별 (최근 6시간, 2017+) ---';
				IF CONVERT(INT, SERVERPROPERTY('ProductMajorVersion')) >= 14
				BEGIN
					SET @Sql = N'
					SELECT TOP (25)
							[section]		= N''D4-2'',
							proc_name		= ISNULL(OBJECT_NAME(q.object_id), N''(adhoc)''),
							q.query_id, ws.plan_id,
							ws.wait_category_desc,
							total_wait_sec	= CAST(SUM(ws.total_query_wait_time_ms) / 1000.0 AS DECIMAL(18,2)),
							avg_wait_ms		= CAST(AVG(ws.avg_query_wait_time_ms) AS DECIMAL(18,3)),
							max_wait_ms		= CAST(MAX(ws.max_query_wait_time_ms) AS DECIMAL(18,3)),
							stmt			= SUBSTRING(MAX(qt.query_sql_text), 1, 300)
					FROM	sys.query_store_wait_stats AS ws
					JOIN	sys.query_store_plan AS p ON p.plan_id = ws.plan_id
					JOIN	sys.query_store_query AS q ON q.query_id = p.query_id
					JOIN	sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
					JOIN	sys.query_store_runtime_stats_interval AS rsi ON rsi.runtime_stats_interval_id = ws.runtime_stats_interval_id
					WHERE	rsi.start_time > DATEADD(HOUR, -6, SYSDATETIMEOFFSET())
					GROUP BY q.object_id, q.query_id, ws.plan_id, ws.wait_category_desc
					ORDER BY MAX(ws.max_query_wait_time_ms) DESC;';
					EXEC @ExecInDB @Sql;
				END
			END
			ELSE
				PRINT N'  (Query Store 비활성 - 건너뜀)';
		END

		/*==========================================================================================
		  [D5] 계획 캐시 오염 - 파라미터화 실패로 같은 모양의 쿼리가 계획을 하나씩 차지하는 경우
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: 계획 캐시 오염 (동일 query_hash 다중 계획) ===';
			SELECT TOP (20)
					[section]		= N'D5',
					qs.query_hash,
					distinct_plans	= COUNT(DISTINCT qs.plan_handle),
					total_exec		= SUM(qs.execution_count),
					cache_mb		= CAST(SUM(CAST(cp.size_in_bytes AS BIGINT)) / 1048576.0 AS DECIMAL(12,2)),
					sample_stmt		= MAX(SUBSTRING(st.text, 1, 300))
			FROM	sys.dm_exec_query_stats AS qs
			JOIN	sys.dm_exec_cached_plans AS cp ON cp.plan_handle = qs.plan_handle
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			GROUP BY qs.query_hash
			HAVING	COUNT(DISTINCT qs.plan_handle) > 5
			ORDER BY COUNT(DISTINCT qs.plan_handle) DESC;
		END

		/*==========================================================================================
		  [D6] 강제 계획 / 계획 가이드 - 누가 계획을 고정해 뒀는지 확인
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D6') = 1
		BEGIN
			PRINT N'=== [D6] DRILL: 강제 계획 / 계획 가이드 ===';
			IF @IsQsOn = 1
			BEGIN
				SET @Sql = N'
				SELECT	[section]	= N''D6-1'',
						q.query_id, p.plan_id,
						proc_name	= ISNULL(OBJECT_NAME(q.object_id), N''(adhoc)''),
						p.is_forced_plan,
						p.force_failure_count,
						p.last_force_failure_reason_desc,
						p.last_compile_start_time,
						stmt		= SUBSTRING(qt.query_sql_text, 1, 400)
				FROM	sys.query_store_plan AS p
				JOIN	sys.query_store_query AS q ON q.query_id = p.query_id
				JOIN	sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
				WHERE	p.is_forced_plan = 1;';
				EXEC @ExecInDB @Sql;
			END

			SET @Sql = N'
			SELECT	[section] = N''D6-2'', plan_guide = pg.name, pg.scope_type_desc, pg.is_disabled, pg.hints, pg.create_date
			FROM	sys.plan_guides AS pg;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [D7] 안티패턴 정적 탐지 - 정의문에서 위험 구문을 찾는다. 1 이라고 곧 문제는 아니다 (체크리스트).
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D7') = 1
		BEGIN
			PRINT N'=== [D7] DRILL: SP 안티패턴 정적 탐지 ===';
			SET @Sql = N'
			SELECT	[section]		= N''D7'',
					object_name		= OBJECT_SCHEMA_NAME(m.object_id) + N''.'' + OBJECT_NAME(m.object_id),
					object_type		= o.type_desc,
					has_cursor		= CASE WHEN m.definition LIKE N''%DECLARE%CURSOR%'' THEN 1 ELSE 0 END,
					has_while		= CASE WHEN m.definition LIKE N''%WHILE%'' THEN 1 ELSE 0 END,
					has_nolock		= CASE WHEN m.definition LIKE N''%NOLOCK%'' THEN 1 ELSE 0 END,
					has_holdlock	= CASE WHEN m.definition LIKE N''%HOLDLOCK%'' OR m.definition LIKE N''%SERIALIZABLE%'' THEN 1 ELSE 0 END,
					has_updlock		= CASE WHEN m.definition LIKE N''%UPDLOCK%'' THEN 1 ELSE 0 END,
					has_recompile	= CASE WHEN m.definition LIKE N''%RECOMPILE%'' THEN 1 ELSE 0 END,
					has_index_hint	= CASE WHEN m.definition LIKE N''%WITH%(%INDEX(%'' THEN 1 ELSE 0 END,
					has_tablevar	= CASE WHEN m.definition LIKE N''%DECLARE%TABLE%'' THEN 1 ELSE 0 END,
					has_temptable	= CASE WHEN m.definition LIKE N''%#%'' THEN 1 ELSE 0 END,
					has_waitfor		= CASE WHEN m.definition LIKE N''%WAITFOR%'' THEN 1 ELSE 0 END,
					has_xact_abort	= CASE WHEN m.definition LIKE N''%XACT_ABORT%'' THEN 1 ELSE 0 END,
					has_try_catch	= CASE WHEN m.definition LIKE N''%BEGIN TRY%'' THEN 1 ELSE 0 END,
					def_lines		= LEN(m.definition) - LEN(REPLACE(m.definition, CHAR(10), N'''')) + 1
			FROM	sys.sql_modules AS m
			JOIN	sys.objects AS o ON o.object_id = m.object_id
			WHERE	o.type IN (N''P'', N''TF'', N''IF'', N''FN'', N''TR'')
			AND		(@ModuleFilter IS NULL OR OBJECT_NAME(m.object_id) LIKE @ModuleFilter)
			-- 신호가 하나도 없는 모듈은 제외한다
			AND		(m.definition LIKE N''%DECLARE%CURSOR%''	OR m.definition LIKE N''%WHILE%''
				  OR m.definition LIKE N''%NOLOCK%''			OR m.definition LIKE N''%HOLDLOCK%''
				  OR m.definition LIKE N''%SERIALIZABLE%''		OR m.definition LIKE N''%UPDLOCK%''
				  OR m.definition LIKE N''%RECOMPILE%''			OR m.definition LIKE N''%WITH%(%INDEX(%''
				  OR m.definition LIKE N''%WAITFOR%'')
			ORDER BY object_name;';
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
EXEC dbo.uspPerfQueryPlan N'AdventureWorks2017'
EXEC dbo.uspPerfQueryPlan N'AdventureWorks2017', N'DRILL'
EXEC dbo.uspPerfQueryPlan N'AdventureWorks2017', N'D1', @Proc = N'dbo.uspGetBillOfMaterials'
EXEC dbo.uspPerfQueryPlan N'AdventureWorks2017', N'D7', @ModuleFilter = N'usp%'
*/
