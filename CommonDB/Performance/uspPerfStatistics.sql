-- [Performance] 12 통계 / 카디널리티 추정
--   "옵티마이저가 보고 있는 세상이 실제와 같은가". 회전이 빠른 테이블은 자동 갱신 임계치를 금방 넘고,
--   갱신이 늦으면 추정 행수가 어긋나 잘못된 조인 / 정렬 스필 / 과대 그랜트로 나타난다.
--   [수집]  A~D   : 통계 최신성 / 자동 갱신 설정 / 핫 테이블 집중 / 낮은 샘플링
--   [DRILL] D1~D5 : 히스토그램 / 추정 오차 큰 쿼리 / 통계 없는 컬럼 / 갱신 스크립트(출력 전용) / 갱신 대기
CREATE PROCEDURE [dbo].[uspPerfStatistics]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB)
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
	@HotTableCount	INT				= 10,		-- [C][D3] 활동 상위 테이블 수
	@TableFilter	NVARCHAR(200)	= NULL,		-- [C][D3] 테이블 이름 패턴. NULL = 자동 선정
	@Tbl			NVARCHAR(300)	= NULL,		-- [D1] 테이블 (schema.table). NULL = 변경률 1위 통계 자동
	@Stat			SYSNAME			= NULL		-- [D1] 통계 이름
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
			@Sql		NVARCHAR(MAX),
			-- [C][D3] 공통: 활동 상위 테이블 선정 (각 동적 배치 앞에 붙인다)
			@HotSql		NVARCHAR(MAX) = N'
			DECLARE @hot TABLE (object_id INT PRIMARY KEY);
			INSERT INTO @hot (object_id)
			SELECT TOP (@HotTableCount) os.object_id
			FROM	sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
			WHERE	OBJECTPROPERTY(os.object_id, ''IsUserTable'') = 1
			AND		(@TableFilter IS NULL OR OBJECT_NAME(os.object_id) LIKE @TableFilter)
			GROUP BY os.object_id
			ORDER BY SUM(os.leaf_insert_count + os.leaf_delete_count + os.leaf_update_count
						 + os.range_scan_count + os.singleton_lookup_count) DESC;';

	BEGIN TRY
		PRINT N'===== [12] 통계 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 통계 최신성 - modified_pct = 마지막 갱신 이후 변경 행수 / 현재 행수
		      2016+ (호환성 130+) 자동 갱신 임계치는 SQRT(1000 * rows)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 통계 최신성 (변경률 순) ===';
			SET @Sql = N'
			SELECT TOP (50)
					[section]			= N''A'',
					table_name			= OBJECT_SCHEMA_NAME(s.object_id) + N''.'' + OBJECT_NAME(s.object_id),
					stat_name			= s.name,
					s.stats_id,
					is_index_stat		= CASE WHEN i.index_id IS NOT NULL THEN 1 ELSE 0 END,
					s.auto_created,
					s.user_created,
					filter_def			= s.filter_definition,
					s.no_recompute,
					s.is_incremental,
					rows_total			= sp.rows,
					rows_sampled		= sp.rows_sampled,
					sample_pct			= CAST(100.0 * sp.rows_sampled / NULLIF(sp.rows, 0) AS DECIMAL(5,1)),
					modification_cnt	= sp.modification_counter,
					modified_pct		= CAST(100.0 * sp.modification_counter / NULLIF(sp.rows, 0) AS DECIMAL(10,1)),
					auto_threshold		= CAST(SQRT(1000.0 * NULLIF(sp.rows, 0)) AS INT),
					over_threshold		= CASE WHEN sp.modification_counter > SQRT(1000.0 * NULLIF(sp.rows, 0))
											   THEN N''!! 임계치 초과 (갱신 대기 중)'' ELSE N''OK'' END,
					last_updated		= sp.last_updated,
					stale_hours			= DATEDIFF(HOUR, sp.last_updated, GETDATE()),
					sp.steps,
					sp.unfiltered_rows
			FROM	sys.stats AS s
			CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) AS sp
			LEFT JOIN sys.indexes AS i ON i.object_id = s.object_id AND i.index_id = s.stats_id
			WHERE	OBJECTPROPERTY(s.object_id, ''IsUserTable'') = 1
			AND		sp.rows > 0
			ORDER BY 100.0 * sp.modification_counter / NULLIF(sp.rows, 0) DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [B] 자동 통계 설정 - DB 옵션과 no_recompute (no_recompute = 1 은 자동 갱신 대상에서 빠진다)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] 자동 통계 설정 ===';
			SET @Sql = N'
			SELECT	[section]				= N''B'',
					db_name					= d.name,
					auto_create_stats		= d.is_auto_create_stats_on,
					auto_update_stats		= d.is_auto_update_stats_on,
					auto_update_stats_async	= d.is_auto_update_stats_async_on,
					auto_create_incremental	= d.is_auto_create_stats_incremental_on,
					compat_level			= d.compatibility_level,
					legacy_ce				= (SELECT value FROM sys.database_scoped_configurations WHERE name = N''LEGACY_CARDINALITY_ESTIMATION''),
					param_sniffing_opt		= (SELECT value FROM sys.database_scoped_configurations WHERE name = N''PARAMETER_SNIFFING''),
					query_optimizer_hotfix	= (SELECT value FROM sys.database_scoped_configurations WHERE name = N''QUERY_OPTIMIZER_HOTFIXES'')
			FROM	sys.databases AS d
			WHERE	d.database_id = DB_ID();

			SELECT	[section]	= N''B-2'',
					table_name	= OBJECT_SCHEMA_NAME(s.object_id) + N''.'' + OBJECT_NAME(s.object_id),
					stat_name	= s.name,
					s.no_recompute,
					sp.rows, sp.modification_counter, sp.last_updated
			FROM	sys.stats AS s
			CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) AS sp
			WHERE	s.no_recompute = 1
			AND		OBJECTPROPERTY(s.object_id, ''IsUserTable'') = 1
			ORDER BY table_name, s.name;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [C] 활동이 많은 테이블의 통계 집중 점검 - 상위 @HotTableCount 개 (또는 @TableFilter)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] 활동 상위 테이블의 통계 ===';
			SET @Sql = @HotSql + N'
			SELECT	[section]		= N''C'',
					table_name		= OBJECT_SCHEMA_NAME(s.object_id) + N''.'' + OBJECT_NAME(s.object_id),
					stat_name		= s.name,
					stat_cols		= (SELECT STRING_AGG(c.name, N'','') WITHIN GROUP (ORDER BY sc.stats_column_id)
									   FROM	sys.stats_columns AS sc
									   JOIN	sys.columns AS c ON c.object_id = sc.object_id AND c.column_id = sc.column_id
									   WHERE sc.object_id = s.object_id AND sc.stats_id = s.stats_id),
					s.auto_created,
					sp.rows,
					sp.rows_sampled,
					sample_pct		= CAST(100.0 * sp.rows_sampled / NULLIF(sp.rows, 0) AS DECIMAL(5,1)),
					sp.modification_counter,
					modified_pct	= CAST(100.0 * sp.modification_counter / NULLIF(sp.rows, 0) AS DECIMAL(10,1)),
					sp.steps,
					sp.last_updated,
					stale_min		= DATEDIFF(MINUTE, sp.last_updated, GETDATE())
			FROM	sys.stats AS s
			OUTER APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) AS sp
			WHERE	s.object_id IN (SELECT object_id FROM @hot)
			ORDER BY table_name, s.name;';
			EXEC @ExecInDB @Sql, N'@HotTableCount INT, @TableFilter NVARCHAR(200)',
					@HotTableCount = @HotTableCount, @TableFilter = @TableFilter;
		END

		/*==========================================================================================
		  [D] 샘플링 비율이 낮은 통계 (50% 미만, 행 1만 이상) - 큰 테이블의 기본 샘플링은 몇 %밖에 안 된다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] 낮은 샘플링 비율 통계 (50% 미만, 행 1만 이상) ===';
			SET @Sql = N'
			SELECT	[section]	= N''D'',
					table_name	= OBJECT_SCHEMA_NAME(s.object_id) + N''.'' + OBJECT_NAME(s.object_id),
					stat_name	= s.name,
					sp.rows, sp.rows_sampled,
					sample_pct	= CAST(100.0 * sp.rows_sampled / NULLIF(sp.rows, 0) AS DECIMAL(5,1)),
					sp.steps, sp.last_updated,
					sp.modification_counter
			FROM	sys.stats AS s
			CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) AS sp
			WHERE	OBJECTPROPERTY(s.object_id, ''IsUserTable'') = 1
			AND		sp.rows > 10000
			AND		100.0 * sp.rows_sampled / NULLIF(sp.rows, 0) < 50
			ORDER BY sp.rows DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [D1] 통계 히스토그램 - 옵티마이저가 실제로 무엇을 보고 있는지
		       @Tbl/@Stat 미지정 시 변경률 1위 통계(행 1000 이상) 자동 선택
		       range_high_key 구간별 equal_rows / average_range_rows 가 실제 분포와 다르면 추정이 틀린다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			DECLARE @ObjId INT;

			SET @Sql = N'
			IF @Tbl IS NULL OR @Stat IS NULL
				SELECT TOP (1)
						@Tbl	= QUOTENAME(OBJECT_SCHEMA_NAME(s.object_id)) + N''.'' + QUOTENAME(OBJECT_NAME(s.object_id)),
						@Stat	= s.name
				FROM	sys.stats AS s
				CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) AS sp
				WHERE	OBJECTPROPERTY(s.object_id, ''IsUserTable'') = 1
				AND		sp.rows > 1000
				ORDER BY 1.0 * sp.modification_counter / NULLIF(sp.rows, 0) DESC;
			SET @ObjId = OBJECT_ID(@Tbl, N''U'');';
			EXEC @ExecInDB @Sql, N'@Tbl NVARCHAR(300) OUTPUT, @Stat SYSNAME OUTPUT, @ObjId INT OUTPUT',
					@Tbl = @Tbl OUTPUT, @Stat = @Stat OUTPUT, @ObjId = @ObjId OUTPUT;

			PRINT N'=== [D1] DRILL: 통계 히스토그램 (대상: ' + ISNULL(@Tbl, N'(없음)') + N' / ' + ISNULL(@Stat, N'(없음)') + N') ===';

			IF @Tbl IS NOT NULL AND @ObjId IS NULL
				PRINT N'  테이블을 찾을 수 없습니다: ' + @Tbl;
			ELSE IF @ObjId IS NOT NULL
			BEGIN
				SET @Sql = N'
				SELECT	[section]		= N''D1'',
						h.step_number,
						h.range_high_key,
						h.range_rows,
						h.equal_rows,
						h.distinct_range_rows,
						h.average_range_rows
				FROM	sys.stats AS s
				CROSS APPLY sys.dm_db_stats_histogram(s.object_id, s.stats_id) AS h
				WHERE	s.object_id = @ObjId
				AND		s.name = @Stat
				ORDER BY h.step_number;';
				EXEC @ExecInDB @Sql, N'@ObjId INT, @Stat SYSNAME', @ObjId = @ObjId, @Stat = @Stat;
			END
			/*  실제 분포와 대조하려면 (전체 스캔 - 라이브 피크 회피)
				SELECT <통계 선두 컬럼>, actual_rows = COUNT(*) FROM <대상 테이블> WITH (NOLOCK)
				GROUP BY <통계 선두 컬럼> ORDER BY COUNT(*) DESC;
			*/
		END

		/*==========================================================================================
		  [D2] 카디널리티 추정 오차가 큰 쿼리 - 계획 추정 행수 vs 실제 평균 행수 (10배 이상 괴리)
		       통계 또는 파라미터 스니핑 문제 (uspPerfQueryPlan [D3] 과 함께)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 추정 vs 실제 행수 괴리 ===';
			;WITH XMLNAMESPACES (DEFAULT 'http://schemas.microsoft.com/sqlserver/2004/07/showplan')
			, p AS (
				SELECT TOP (150) qs.plan_handle, qs.sql_handle, qs.statement_start_offset, qs.statement_end_offset,
						qs.execution_count, qs.total_rows, qs.total_elapsed_time, qs.total_logical_reads
				FROM	sys.dm_exec_query_stats AS qs
				WHERE	qs.execution_count > 10
				ORDER BY qs.total_elapsed_time DESC
			)
			, e AS (
				SELECT	p.*, st.objectid, st.dbid, st.text, qp.query_plan,
						actual_avg_rows	= 1.0 * p.total_rows / NULLIF(p.execution_count, 0),
						est_rows		= qp.query_plan.value('(//QueryPlan/RelOp/@EstimateRows)[1]', 'float')
				FROM	p
				CROSS APPLY sys.dm_exec_sql_text(p.sql_handle) AS st
				CROSS APPLY sys.dm_exec_query_plan(p.plan_handle) AS qp
				WHERE	st.dbid = @DbId
				AND		p.total_rows > 0
			)
			SELECT	[section]		= N'D2',
					proc_name		= ISNULL(OBJECT_NAME(e.objectid, e.dbid), N'(adhoc)'),
					e.execution_count,
					actual_avg_rows	= CAST(e.actual_avg_rows AS DECIMAL(18,1)),
					est_rows		= CAST(e.est_rows AS DECIMAL(18,1)),
					est_vs_actual	= CAST(e.est_rows / NULLIF(e.actual_avg_rows, 0) AS DECIMAL(18,2)),
					avg_logical_rd	= e.total_logical_reads / NULLIF(e.execution_count, 0),
					avg_elapsed_ms	= CAST(e.total_elapsed_time / 1000.0 / NULLIF(e.execution_count, 0) AS DECIMAL(18,3)),
					has_spill		= e.query_plan.exist('//Warnings/SpillToTempDb'),
					stmt			= SUBSTRING(e.text, e.statement_start_offset / 2 + 1,
										  (CASE WHEN e.statement_end_offset = -1 THEN DATALENGTH(e.text)
												ELSE e.statement_end_offset END - e.statement_start_offset) / 2 + 1)
			FROM	e
			WHERE	e.est_rows / NULLIF(e.actual_avg_rows, 0) > 10
			OR		e.est_rows / NULLIF(e.actual_avg_rows, 0) < 0.1
			ORDER BY e.total_elapsed_time DESC;
		END

		/*==========================================================================================
		  [D3] 통계가 없는 컬럼 (활동 상위 테이블) - 인덱스 선두가 아닌 조건 컬럼은 누락될 수 있다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: 통계 없는 컬럼 (활동 상위 테이블) ===';
			SET @Sql = @HotSql + N'
			SELECT	[section]	= N''D3'',
					table_name	= OBJECT_SCHEMA_NAME(c.object_id) + N''.'' + OBJECT_NAME(c.object_id),
					column_name	= c.name,
					type_name	= TYPE_NAME(c.user_type_id),
					c.is_nullable,
					row_count	= (SELECT SUM(p.rows) FROM sys.partitions AS p
								   WHERE p.object_id = c.object_id AND p.index_id IN (0, 1))
			FROM	sys.columns AS c
			WHERE	c.object_id IN (SELECT object_id FROM @hot)
			AND		c.is_computed = 0
			AND		TYPE_NAME(c.user_type_id) NOT IN (N''text'', N''ntext'', N''image'', N''xml'',
													  N''geography'', N''geometry'', N''hierarchyid'')
			AND		NOT EXISTS (SELECT 1 FROM sys.stats_columns AS sc
								WHERE sc.object_id = c.object_id AND sc.column_id = c.column_id)
			ORDER BY table_name, c.column_id;';
			EXEC @ExecInDB @Sql, N'@HotTableCount INT, @TableFilter NVARCHAR(200)',
					@HotTableCount = @HotTableCount, @TableFilter = @TableFilter;
		END

		/*==========================================================================================
		  [D4] 통계 갱신 스크립트 생성 - 임계치를 넘은 통계만. ※ 출력만 하고 실행하지 않는다
		       갱신은 계획 재컴파일을 유발하므로 부하 낮은 시간대에 검토 후 수동 실행
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 통계 갱신 스크립트 (출력 전용) ===';
			SET @Sql = N'
			SELECT	[section]		= N''D4'',
					table_name		= OBJECT_SCHEMA_NAME(s.object_id) + N''.'' + OBJECT_NAME(s.object_id),
					stat_name		= s.name,
					modified_pct	= CAST(100.0 * sp.modification_counter / NULLIF(sp.rows, 0) AS DECIMAL(10,1)),
					sp.rows,
					sp.last_updated,
					update_stmt		= N''USE '' + QUOTENAME(DB_NAME()) + N''; UPDATE STATISTICS ''
									  + QUOTENAME(OBJECT_SCHEMA_NAME(s.object_id)) + N''.'' + QUOTENAME(OBJECT_NAME(s.object_id))
									  + N'' ('' + QUOTENAME(s.name) + N'') WITH FULLSCAN;''
			FROM	sys.stats AS s
			CROSS APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) AS sp
			WHERE	OBJECTPROPERTY(s.object_id, ''IsUserTable'') = 1
			AND		sp.rows > 0
			AND		sp.modification_counter > SQRT(1000.0 * sp.rows)
			ORDER BY 100.0 * sp.modification_counter / NULLIF(sp.rows, 0) DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [D5] 자동 통계 갱신이 쿼리를 막고 있는지 - 동기 갱신이면 그 쿼리가 통째로 멈춘다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: 통계 갱신 관련 대기 ===';
			SELECT	[section]	= N'D5',
					ws.wait_type, ws.waiting_tasks_count,
					wait_sec	= CAST(ws.wait_time_ms / 1000.0 AS DECIMAL(18,2)),
					avg_wait_ms	= CAST(1.0 * ws.wait_time_ms / NULLIF(ws.waiting_tasks_count, 0) AS DECIMAL(18,3)),
					meaning		= CASE ws.wait_type
									  WHEN N'ASYNC_STATS_UPDATE'              THEN N'비동기 통계 갱신 작업'
									  WHEN N'WAIT_ON_SYNC_STATISTICS_REFRESH' THEN N'동기 통계 갱신 대기 - 쿼리가 멈춰 있음'
									  ELSE N'' END,
					async_on	= (SELECT is_auto_update_stats_async_on FROM sys.databases WHERE database_id = @DbId)
			FROM	sys.dm_os_wait_stats AS ws
			WHERE	ws.wait_type IN (N'ASYNC_STATS_UPDATE', N'WAIT_ON_SYNC_STATISTICS_REFRESH')
			AND		ws.waiting_tasks_count > 0;

			PRINT N'--- [D5-2] 지금 통계 갱신 중인 요청 ---';
			SELECT	[section]	= N'D5-2',
					r.session_id, r.command, r.status, r.percent_complete,
					elapsed_sec	= r.total_elapsed_time / 1000,
					r.wait_type,
					stmt		= SUBSTRING(st.text, 1, 400)
			FROM	sys.dm_exec_requests AS r
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	r.session_id <> @@SPID
			AND		(r.command LIKE N'%STATS%'
					 OR st.text LIKE N'%UPDATE STATISTICS%'
					 OR r.wait_type IN (N'ASYNC_STATS_UPDATE', N'WAIT_ON_SYNC_STATISTICS_REFRESH'));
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
EXEC dbo.uspPerfStatistics N'AdventureWorks2017'
EXEC dbo.uspPerfStatistics N'AdventureWorks2017', N'DRILL'
EXEC dbo.uspPerfStatistics N'AdventureWorks2017', N'D1', @Tbl = N'Sales.SalesOrderDetail', @Stat = N'PK_SalesOrderDetail_SalesOrderID_SalesOrderDetailID'
*/
