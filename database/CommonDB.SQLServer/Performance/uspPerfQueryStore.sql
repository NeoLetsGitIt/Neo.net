-- [Performance] Query Store 진단 / 모니터링 (2016+, 섹션별 최소 버전은 헤더 참고)
--   [1]  상태/설정            [2]  권장 설정 템플릿 (스크립트 텍스트만 반환)
--   [3]  리소스 소비 TOP N    [4]  플랜 회귀 탐지          [5]  다중 플랜 쿼리 (스니핑 후보)
--   [6]  대기 통계 TOP N (2017+)                            [7]  특정 개체 추적 (@ObjectName)
--   [8]  query_id 시간대별 추이 (@QueryId)                  [9]  강제 플랜 현황
--   [10] 실행 계획 XML (@PlanId)                            [11] 저장소 공간 상위 소비자
--   [12] Query Store 힌트 (2022+)                           [13] 관리 프로시저 템플릿 (스크립트 텍스트만 반환)
--   @Section = NULL 이면 1,3,4,5,6,9,11,12 + (@ObjectName → 7, @QueryId → 8, @PlanId → 10)
--   ※ 읽기 전용. force/unforce/remove/clear 등은 실행하지 않고 [2][13] 템플릿 텍스트로만 제공한다.
--     @FlushFirst = 1 은 sp_query_store_flush_db (메모리 버퍼를 디스크로 내림, 데이터 변경 없음) 만 실행한다.
--   단위: duration / cpu_time = 마이크로초(us), io_reads = 8KB 페이지. 평균은 실행횟수 가중평균으로 집계한다.
CREATE PROCEDURE [dbo].[uspPerfQueryStore]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB)
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 기본 세트, 'ALL', '3,4,8'
	@TopN			INT				= 20,		-- [3][6][11] 상위 N
	@HoursBack		INT				= 1,		-- [3] 최근 N 시간
	@BaseFromDays	INT				= 7,		-- [4] 기준 구간 : N일 전 ~
	@BaseToDays		INT				= 1,		-- [4]             M일 전
	@CurDays		INT				= 1,		-- [4] 비교 구간 : 최근 N일. [6] 대기 통계 구간
	@SlowdownX		DECIMAL(5,2)	= 2.0,		-- [4] 몇 배 이상 느려진 것만
	@MinAvgMs		INT				= 50,		-- [4] 이보다 빠른 쿼리는 노이즈로 제외
	@MinExecs		INT				= 10,		-- [4] 최소 실행 수
	@DaysBack		INT				= 7,		-- [5][7][8] 최근 N일
	@MinPlans		INT				= 2,		-- [5] 최소 플랜 수
	@ObjectName		NVARCHAR(300)	= NULL,		-- [7] 대상 개체 (schema.name)
	@QueryId		BIGINT			= NULL,		-- [8] 대상 query_id
	@PlanId			BIGINT			= NULL,		-- [10] 대상 plan_id
	@FlushFirst		BIT				= 0			-- 1 = 조회 전에 sp_query_store_flush_db 실행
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

	-- 기본 세트: 입력 파라미터가 있는 드릴 섹션은 자동 포함
	IF @Section IS NULL
		SET @Section = N'1,3,4,5,6,9,11,12'
					 + CASE WHEN @ObjectName IS NOT NULL THEN N',7'  ELSE N'' END
					 + CASE WHEN @QueryId    IS NOT NULL THEN N',8'  ELSE N'' END
					 + CASE WHEN @PlanId     IS NOT NULL THEN N',10' ELSE N'' END;

	DECLARE @ExecInDB	NVARCHAR(300) = QUOTENAME(@DatabaseName) + N'.sys.sp_executesql',
			@Sql		NVARCHAR(MAX) = N'',
			@Params		NVARCHAR(MAX) = N'@TopN INT, @HoursBack INT, @BaseFromDays INT, @BaseToDays INT, @CurDays INT,
										  @SlowdownX DECIMAL(5,2), @MinAvgMs INT, @MinExecs INT, @DaysBack INT, @MinPlans INT,
										  @ObjectName NVARCHAR(300), @QueryId BIGINT, @PlanId BIGINT',
			@Major		INT = CONVERT(INT, SERVERPROPERTY('ProductMajorVersion')),
			@IsQsOn		BIT = (SELECT is_query_store_on FROM sys.databases WHERE database_id = @DbId);

	BEGIN TRY
		PRINT N'===== [QS] Query Store / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		IF @FlushFirst = 1 AND @IsQsOn = 1
		BEGIN
			-- 기록은 비동기라 방금 실행한 쿼리가 바로 안 보일 수 있다
			DECLARE @Flush NVARCHAR(300) = QUOTENAME(@DatabaseName) + N'.sys.sp_query_store_flush_db';
			EXEC @Flush;
			PRINT N'  sp_query_store_flush_db 실행 완료';
		END

		/*==========================================================================================
		  [1] 상태 / 설정 - actual_state 가 READ_WRITE 가 아니면 수집이 멈춘 것. 사용률 90% 초과 시 곧 READ_ONLY
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'1') = 1
		BEGIN
			PRINT N'=== [1] Query Store 상태 / 설정 ===';
			SET @Sql = N'
			SELECT	[section]				= N''1'',
					db_name					= DB_NAME(),
					actual_state			= qso.actual_state_desc,
					desired_state			= qso.desired_state_desc,
					readonly_reason			= CASE WHEN qso.readonly_reason = 0 THEN N''-''
												   ELSE STUFF(
														  CASE WHEN qso.readonly_reason &      1 =      1 THEN N'', DB가 READ_ONLY''        ELSE N'''' END
														+ CASE WHEN qso.readonly_reason &      2 =      2 THEN N'', DB가 SINGLE_USER''      ELSE N'''' END
														+ CASE WHEN qso.readonly_reason &      4 =      4 THEN N'', DB가 EMERGENCY''        ELSE N'''' END
														+ CASE WHEN qso.readonly_reason &      8 =      8 THEN N'', 보조 복제본''           ELSE N'''' END
														+ CASE WHEN qso.readonly_reason &  65536 =  65536 THEN N'', 저장소 크기 한계 초과'' ELSE N'''' END
														+ CASE WHEN qso.readonly_reason & 131072 = 131072 THEN N'', 메모리 한계 초과''      ELSE N'''' END
														+ CASE WHEN qso.readonly_reason & 262144 = 262144 THEN N'', 디스크 여유공간 부족''  ELSE N'''' END
														, 1, 2, N'''') END,
					used_mb					= qso.current_storage_size_mb,
					max_mb					= qso.max_storage_size_mb,
					used_pct				= CAST(qso.current_storage_size_mb * 100.0 / NULLIF(qso.max_storage_size_mb, 0) AS DECIMAL(5,1)),
					capture_mode			= qso.query_capture_mode_desc,
					size_based_cleanup		= qso.size_based_cleanup_mode_desc,
					stale_days				= qso.stale_query_threshold_days,
					interval_min			= qso.interval_length_minutes,
					flush_sec				= qso.flush_interval_seconds,
					max_plans_per_query		= qso.max_plans_per_query,
					wait_stats_capture		= ' + CASE WHEN @Major >= 14 THEN N'qso.wait_stats_capture_mode_desc' ELSE N'N''(2017+)''' END + N'
			FROM	sys.database_query_store_options AS qso;

			SELECT	[section]		= N''1-2'',
					queries			= (SELECT COUNT(*) FROM sys.query_store_query),
					plans			= (SELECT COUNT(*) FROM sys.query_store_plan),
					runtime_rows	= (SELECT COUNT(*) FROM sys.query_store_runtime_stats),
					kept_from		= (SELECT MIN(start_time) FROM sys.query_store_runtime_stats_interval),
					kept_to			= (SELECT MAX(end_time)   FROM sys.query_store_runtime_stats_interval);';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [2] 권장 설정 적용 템플릿 - 텍스트만 반환. 검토 후 수동 실행
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'2') = 1
		BEGIN
			PRINT N'=== [2] 권장 설정 템플릿 (실행하지 않음) ===';
			SELECT	[section] = N'2', purpose = t.purpose, script = REPLACE(t.script, N'{DB}', QUOTENAME(@DatabaseName))
			FROM (VALUES
				(1, N'운영 DB 권장값', N'ALTER DATABASE {DB} SET QUERY_STORE = ON;
ALTER DATABASE {DB} SET QUERY_STORE (
      OPERATION_MODE              = READ_WRITE
    , MAX_STORAGE_SIZE_MB         = 2048            -- 2016 기본 100MB 는 너무 작다
    , CLEANUP_POLICY              = (STALE_QUERY_THRESHOLD_DAYS = 30)
    , SIZE_BASED_CLEANUP_MODE     = AUTO            -- 꽉 차서 READ_ONLY 로 떨어지는 사고 방지
    , DATA_FLUSH_INTERVAL_SECONDS = 900
    , INTERVAL_LENGTH_MINUTES     = 30
    , QUERY_CAPTURE_MODE          = AUTO            -- ALL 은 애드혹 폭탄 위험
    , MAX_PLANS_PER_QUERY         = 200
    , WAIT_STATS_CAPTURE_MODE     = ON              -- 2017+
);'),
				(2, N'SP 성능 비교용 테스트 DB (해상도 우선)', N'ALTER DATABASE {DB} SET QUERY_STORE (
      OPERATION_MODE              = READ_WRITE
    , MAX_STORAGE_SIZE_MB         = 1024
    , INTERVAL_LENGTH_MINUTES     = 1
    , DATA_FLUSH_INTERVAL_SECONDS = 60
    , QUERY_CAPTURE_MODE          = ALL
    , SIZE_BASED_CLEANUP_MODE     = AUTO
);'),
				(3, N'2019+ 사용자 정의 캡처 (애드혹 노이즈 제거)', N'ALTER DATABASE {DB} SET QUERY_STORE (
      QUERY_CAPTURE_MODE   = CUSTOM
    , QUERY_CAPTURE_POLICY = (
          STALE_CAPTURE_POLICY_THRESHOLD = 1 HOURS
        , EXECUTION_COUNT                = 30
        , TOTAL_COMPILE_CPU_TIME_MS      = 1000
        , TOTAL_EXECUTION_CPU_TIME_MS    = 100
      )
);')
			) AS t (seq, purpose, script)
			ORDER BY t.seq;
		END

		/*==========================================================================================
		  [3]~[12] 데이터 섹션 - 대상 DB 의 Query Store 를 한 배치로 조회
		==========================================================================================*/
		IF @IsQsOn = 0
		BEGIN
			IF EXISTS (SELECT 1 FROM STRING_SPLIT(N'3,4,5,6,7,8,9,10,11,12', N',') AS s
					   WHERE dbo.ufnPerfSectionEnabled(@Section, s.value) = 1)
				PRINT N'  Query Store 가 꺼져 있어 [3]~[12] 를 건너뜁니다. ([2] 템플릿으로 켤 수 있습니다)';
		END
		ELSE
		BEGIN
			SET @Sql = N'';

			-- [3] 리소스 소비 TOP N (총 CPU 순)
			IF dbo.ufnPerfSectionEnabled(@Section, N'3') = 1
				SET @Sql += N'
			PRINT N''=== [3] 리소스 소비 TOP N (최근 '' + CAST(@HoursBack AS NVARCHAR(10)) + N'' 시간, 총 CPU 순) ==='';
			;WITH agg AS (
				SELECT	p.query_id, p.plan_id,
						execs		= SUM(rs.count_executions),
						tot_cpu_us	= SUM(rs.avg_cpu_time * rs.count_executions),
						tot_dur_us	= SUM(rs.avg_duration * rs.count_executions),
						tot_reads	= SUM(rs.avg_logical_io_reads * rs.count_executions),
						max_dur_us	= MAX(rs.max_duration),
						last_exec	= MAX(rs.last_execution_time)
				FROM	sys.query_store_runtime_stats AS rs
				JOIN	sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
				JOIN	sys.query_store_plan AS p ON p.plan_id = rs.plan_id
				WHERE	i.start_time >= DATEADD(HOUR, -@HoursBack, SYSDATETIMEOFFSET())
				GROUP BY p.query_id, p.plan_id
			)
			SELECT TOP (@TopN)
					[section]		= N''3'',
					a.query_id, a.plan_id,
					object_name		= ISNULL(OBJECT_SCHEMA_NAME(NULLIF(q.object_id, 0)) + N''.'' + OBJECT_NAME(NULLIF(q.object_id, 0)), N''(ad-hoc)''),
					execs			= a.execs,
					total_cpu_ms	= CAST(a.tot_cpu_us / 1000.0 AS DECIMAL(18,1)),
					total_dur_ms	= CAST(a.tot_dur_us / 1000.0 AS DECIMAL(18,1)),
					avg_cpu_ms		= CAST(a.tot_cpu_us / NULLIF(a.execs, 0) / 1000.0 AS DECIMAL(18,2)),
					avg_dur_ms		= CAST(a.tot_dur_us / NULLIF(a.execs, 0) / 1000.0 AS DECIMAL(18,2)),
					max_dur_ms		= CAST(a.max_dur_us / 1000.0 AS DECIMAL(18,2)),
					avg_reads		= CAST(a.tot_reads / NULLIF(a.execs, 0) AS DECIMAL(18,0)),
					a.last_exec,
					p.is_forced_plan,
					query_text		= SUBSTRING(qt.query_sql_text, 1, 300)
			FROM	agg AS a
			JOIN	sys.query_store_plan       AS p  ON p.plan_id  = a.plan_id
			JOIN	sys.query_store_query      AS q  ON q.query_id = a.query_id
			JOIN	sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
			ORDER BY a.tot_cpu_us DESC;';

			-- [4] 플랜 회귀 탐지 - 기준 구간 대비 평균 소요시간이 @SlowdownX 배 이상. current_plans >= 2 이면 [5][8] 로
			IF dbo.ufnPerfSectionEnabled(@Section, N'4') = 1
				SET @Sql += N'
			PRINT N''=== [4] 플랜 회귀 탐지 ==='';
			;WITH base AS (
				SELECT	p.query_id,
						avg_dur_us	= SUM(rs.avg_duration * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0),
						execs		= SUM(rs.count_executions),
						plan_cnt	= COUNT(DISTINCT p.plan_id)
				FROM	sys.query_store_runtime_stats AS rs
				JOIN	sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
				JOIN	sys.query_store_plan AS p ON p.plan_id = rs.plan_id
				WHERE	i.start_time >= DATEADD(DAY, -@BaseFromDays, SYSDATETIMEOFFSET())
				AND		i.start_time <  DATEADD(DAY, -@BaseToDays,   SYSDATETIMEOFFSET())
				GROUP BY p.query_id
			),
			cur AS (
				SELECT	p.query_id,
						avg_dur_us	= SUM(rs.avg_duration * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0),
						avg_cpu_us	= SUM(rs.avg_cpu_time * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0),
						execs		= SUM(rs.count_executions),
						plan_cnt	= COUNT(DISTINCT p.plan_id)
				FROM	sys.query_store_runtime_stats AS rs
				JOIN	sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
				JOIN	sys.query_store_plan AS p ON p.plan_id = rs.plan_id
				WHERE	i.start_time >= DATEADD(DAY, -@CurDays, SYSDATETIMEOFFSET())
				GROUP BY p.query_id
			)
			SELECT	[section]		= N''4'',
					c.query_id,
					object_name		= ISNULL(OBJECT_SCHEMA_NAME(NULLIF(q.object_id, 0)) + N''.'' + OBJECT_NAME(NULLIF(q.object_id, 0)), N''(ad-hoc)''),
					base_avg_ms		= CAST(b.avg_dur_us / 1000.0 AS DECIMAL(18,2)),
					cur_avg_ms		= CAST(c.avg_dur_us / 1000.0 AS DECIMAL(18,2)),
					slowdown_x		= CAST(c.avg_dur_us * 1.0 / NULLIF(b.avg_dur_us, 0) AS DECIMAL(10,2)),
					cur_avg_cpu_ms	= CAST(c.avg_cpu_us / 1000.0 AS DECIMAL(18,2)),
					base_execs		= b.execs,
					cur_execs		= c.execs,
					base_plans		= b.plan_cnt,
					cur_plans		= c.plan_cnt,
					query_text		= SUBSTRING(qt.query_sql_text, 1, 300)
			FROM	cur  AS c
			JOIN	base AS b ON b.query_id = c.query_id
			JOIN	sys.query_store_query      AS q  ON q.query_id = c.query_id
			JOIN	sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
			WHERE	c.avg_dur_us > b.avg_dur_us * @SlowdownX
			AND		c.avg_dur_us > @MinAvgMs * 1000.0
			AND		c.execs      >= @MinExecs
			ORDER BY slowdown_x DESC;';

			-- [5] 다중 플랜 쿼리 - plan_id 별 평균 소요시간 차이가 크면 스니핑 의심. 좋은 플랜은 [9]/[13] 으로 강제
			IF dbo.ufnPerfSectionEnabled(@Section, N'5') = 1
				SET @Sql += N'
			PRINT N''=== [5] 다중 플랜 쿼리 (파라미터 스니핑 후보) ==='';
			;WITH multi AS (
				SELECT	query_id
				FROM	sys.query_store_plan
				GROUP BY query_id
				HAVING	COUNT(DISTINCT plan_id) >= @MinPlans
			)
			SELECT	[section]		= N''5'',
					q.query_id,
					object_name		= ISNULL(OBJECT_SCHEMA_NAME(NULLIF(q.object_id, 0)) + N''.'' + OBJECT_NAME(NULLIF(q.object_id, 0)), N''(ad-hoc)''),
					p.plan_id,
					p.is_forced_plan,
					p.last_compile_start_time,
					execs			= SUM(rs.count_executions),
					avg_dur_ms		= CAST(SUM(rs.avg_duration * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS DECIMAL(18,2)),
					avg_cpu_ms		= CAST(SUM(rs.avg_cpu_time * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS DECIMAL(18,2)),
					avg_reads		= CAST(SUM(rs.avg_logical_io_reads * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS DECIMAL(18,0)),
					avg_mem_pages	= CAST(SUM(rs.avg_query_max_used_memory * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS DECIMAL(18,0)),
					last_exec		= MAX(rs.last_execution_time)
			FROM	multi AS m
			JOIN	sys.query_store_query AS q ON q.query_id = m.query_id
			JOIN	sys.query_store_plan  AS p ON p.query_id = q.query_id
			JOIN	sys.query_store_runtime_stats AS rs ON rs.plan_id = p.plan_id
			JOIN	sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
			WHERE	i.start_time >= DATEADD(DAY, -@DaysBack, SYSDATETIMEOFFSET())
			GROUP BY q.query_id, q.object_id, p.plan_id, p.is_forced_plan, p.last_compile_start_time
			ORDER BY q.query_id, avg_dur_ms DESC;';

			-- [6] 대기 통계 TOP N (2017+) - Lock = 블로킹, Buffer IO = 디스크/인덱스, CPU = 스캔 과다
			IF dbo.ufnPerfSectionEnabled(@Section, N'6') = 1
			BEGIN
				IF @Major < 14
					SET @Sql += N'
			PRINT N''=== [6] 건너뜀 : 대기 통계는 SQL Server 2017 이상에서만 지원 ==='';';
				ELSE
					SET @Sql += N'
			PRINT N''=== [6] 대기 통계 TOP N (최근 '' + CAST(@CurDays AS NVARCHAR(10)) + N'' 일) ==='';
			SELECT TOP (@TopN)
					[section]		= N''6'',
					q.query_id,
					object_name		= ISNULL(OBJECT_SCHEMA_NAME(NULLIF(q.object_id, 0)) + N''.'' + OBJECT_NAME(NULLIF(q.object_id, 0)), N''(ad-hoc)''),
					wait_category	= ws.wait_category_desc,
					total_wait_ms	= CAST(SUM(ws.total_query_wait_time_ms) AS BIGINT),
					avg_wait_ms		= CAST(AVG(ws.avg_query_wait_time_ms) AS DECIMAL(18,2)),
					pct				= CAST(SUM(ws.total_query_wait_time_ms * 1.0)
										   / NULLIF(SUM(SUM(ws.total_query_wait_time_ms * 1.0)) OVER (), 0) * 100 AS DECIMAL(5,2)),
					query_text		= SUBSTRING(qt.query_sql_text, 1, 200)
			FROM	sys.query_store_wait_stats AS ws
			JOIN	sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = ws.runtime_stats_interval_id
			JOIN	sys.query_store_plan       AS p  ON p.plan_id  = ws.plan_id
			JOIN	sys.query_store_query      AS q  ON q.query_id = p.query_id
			JOIN	sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
			WHERE	i.start_time >= DATEADD(DAY, -@CurDays, SYSDATETIMEOFFSET())
			GROUP BY q.query_id, q.object_id, ws.wait_category_desc, qt.query_sql_text
			ORDER BY total_wait_ms DESC;';
			END

			-- [7] 특정 개체(SP / 함수 / 트리거) 추적 - 수정 전 / 후 비교
			IF dbo.ufnPerfSectionEnabled(@Section, N'7') = 1
				SET @Sql += N'
			PRINT N''=== [7] 개체 추적 : '' + ISNULL(@ObjectName, N''(@ObjectName 미지정)'') + N'' ==='';
			IF @ObjectName IS NOT NULL AND OBJECT_ID(@ObjectName) IS NULL
				PRINT N''  개체를 찾을 수 없습니다: '' + @ObjectName;
			ELSE IF @ObjectName IS NOT NULL
				SELECT	[section]		= N''7'',
						q.query_id, p.plan_id,
						p.is_forced_plan,
						q.count_compiles,
						execs			= SUM(rs.count_executions),
						avg_dur_ms		= CAST(SUM(rs.avg_duration * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS DECIMAL(18,2)),
						max_dur_ms		= CAST(MAX(rs.max_duration) / 1000.0 AS DECIMAL(18,2)),
						avg_cpu_ms		= CAST(SUM(rs.avg_cpu_time * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) / 1000.0 AS DECIMAL(18,2)),
						avg_reads		= CAST(SUM(rs.avg_logical_io_reads * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS DECIMAL(18,0)),
						avg_rows		= CAST(SUM(rs.avg_rowcount * rs.count_executions) / NULLIF(SUM(rs.count_executions), 0) AS DECIMAL(18,1)),
						last_exec		= MAX(rs.last_execution_time),
						query_text		= SUBSTRING(qt.query_sql_text, 1, 400)
				FROM	sys.query_store_query      AS q
				JOIN	sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
				JOIN	sys.query_store_plan       AS p  ON p.query_id = q.query_id
				JOIN	sys.query_store_runtime_stats AS rs ON rs.plan_id = p.plan_id
				JOIN	sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
				WHERE	q.object_id = OBJECT_ID(@ObjectName)
				AND		i.start_time >= DATEADD(DAY, -@DaysBack, SYSDATETIMEOFFSET())
				GROUP BY q.query_id, p.plan_id, p.is_forced_plan, q.count_compiles, qt.query_sql_text
				ORDER BY avg_dur_ms DESC;';

			-- [8] 특정 query_id 의 시간대별 추이 - 플랜이 언제 바뀌었고 그때 성능이 어떻게 변했는지
			IF dbo.ufnPerfSectionEnabled(@Section, N'8') = 1
				SET @Sql += N'
			PRINT N''=== [8] query_id 시간대별 추이 : '' + ISNULL(CAST(@QueryId AS NVARCHAR(20)), N''(@QueryId 미지정)'') + N'' ==='';
			IF @QueryId IS NOT NULL
				SELECT	[section]		= N''8'',
						interval_start	= i.start_time,
						rs.plan_id,
						p.is_forced_plan,
						execs			= rs.count_executions,
						avg_dur_ms		= CAST(rs.avg_duration   / 1000.0 AS DECIMAL(18,2)),
						min_dur_ms		= CAST(rs.min_duration   / 1000.0 AS DECIMAL(18,2)),
						max_dur_ms		= CAST(rs.max_duration   / 1000.0 AS DECIMAL(18,2)),
						stdev_dur_ms	= CAST(rs.stdev_duration / 1000.0 AS DECIMAL(18,2)),
						avg_cpu_ms		= CAST(rs.avg_cpu_time   / 1000.0 AS DECIMAL(18,2)),
						avg_reads		= CAST(rs.avg_logical_io_reads AS DECIMAL(18,0)),
						avg_mem_pages	= CAST(rs.avg_query_max_used_memory AS DECIMAL(18,0)),
						rs.avg_dop,
						rs.execution_type_desc
				FROM	sys.query_store_runtime_stats AS rs
				JOIN	sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
				JOIN	sys.query_store_plan AS p ON p.plan_id = rs.plan_id
				WHERE	p.query_id = @QueryId
				AND		i.start_time >= DATEADD(DAY, -@DaysBack, SYSDATETIMEOFFSET())
				ORDER BY i.start_time, rs.plan_id;';

			-- [9] 강제 플랜 현황 - force_failure_count > 0 이면 강제가 조용히 실패한 것. 강제는 임시 조치
			IF dbo.ufnPerfSectionEnabled(@Section, N'9') = 1
				SET @Sql += N'
			PRINT N''=== [9] 강제 플랜 현황 ==='';
			SELECT	[section]			= N''9'',
					q.query_id, p.plan_id,
					object_name			= ISNULL(OBJECT_SCHEMA_NAME(NULLIF(q.object_id, 0)) + N''.'' + OBJECT_NAME(NULLIF(q.object_id, 0)), N''(ad-hoc)''),
					p.is_forced_plan,
					p.force_failure_count,
					p.last_force_failure_reason_desc,
					p.last_compile_start_time,
					unforce_template	= N''EXEC '' + QUOTENAME(DB_NAME()) + N''.sys.sp_query_store_unforce_plan @query_id = ''
										  + CAST(q.query_id AS NVARCHAR(20)) + N'', @plan_id = '' + CAST(p.plan_id AS NVARCHAR(20)) + N'';'',
					query_text			= SUBSTRING(qt.query_sql_text, 1, 300)
			FROM	sys.query_store_plan       AS p
			JOIN	sys.query_store_query      AS q  ON q.query_id = p.query_id
			JOIN	sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
			WHERE	p.is_forced_plan = 1
			ORDER BY p.force_failure_count DESC, q.query_id;';

			-- [10] 실행 계획 XML - 결과 그리드의 XML 을 클릭하면 SSMS 가 그래픽 계획으로 연다
			IF dbo.ufnPerfSectionEnabled(@Section, N'10') = 1
				SET @Sql += N'
			PRINT N''=== [10] 실행 계획 XML : '' + ISNULL(CAST(@PlanId AS NVARCHAR(20)), N''(@PlanId 미지정)'') + N'' ==='';
			IF @PlanId IS NOT NULL
				SELECT	[section]			= N''10'',
						p.plan_id, p.query_id,
						p.is_forced_plan,
						p.compatibility_level,
						p.query_plan_hash,
						p.count_compiles,
						avg_compile_ms		= CAST(p.avg_compile_duration / 1000.0 AS DECIMAL(18,2)),
						query_plan			= TRY_CAST(p.query_plan AS XML),
						force_template		= N''EXEC '' + QUOTENAME(DB_NAME()) + N''.sys.sp_query_store_force_plan @query_id = ''
											  + CAST(p.query_id AS NVARCHAR(20)) + N'', @plan_id = '' + CAST(p.plan_id AS NVARCHAR(20)) + N'';''
				FROM	sys.query_store_plan AS p
				WHERE	p.plan_id = @PlanId;';

			-- [11] 저장소 공간 상위 소비자 - 저장소가 빨리 차오를 때. 보통 애드혹 쿼리 폭탄
			IF dbo.ufnPerfSectionEnabled(@Section, N'11') = 1
				SET @Sql += N'
			PRINT N''=== [11] 저장소 공간 상위 소비자 ==='';
			SELECT TOP (@TopN)
					[section]	= N''11'',
					q.query_id,
					object_name	= ISNULL(OBJECT_SCHEMA_NAME(NULLIF(q.object_id, 0)) + N''.'' + OBJECT_NAME(NULLIF(q.object_id, 0)), N''(ad-hoc)''),
					plans		= COUNT(p.plan_id),
					plan_mb		= CAST(SUM(DATALENGTH(p.query_plan)) / 1024.0 / 1024.0 AS DECIMAL(18,3)),
					text_kb		= CAST(MAX(DATALENGTH(qt.query_sql_text)) / 1024.0 AS DECIMAL(18,2)),
					query_text	= SUBSTRING(qt.query_sql_text, 1, 200)
			FROM	sys.query_store_plan       AS p
			JOIN	sys.query_store_query      AS q  ON q.query_id = p.query_id
			JOIN	sys.query_store_query_text AS qt ON qt.query_text_id = q.query_text_id
			GROUP BY q.query_id, q.object_id, qt.query_sql_text
			ORDER BY plan_mb DESC;

			-- 한 번만 실행되고 버려진 애드혹 쿼리 (캡처 모드 조정 판단용)
			SELECT	[section]			= N''11-2'',
					one_shot_adhoc		= COUNT(*),
					total_execs			= SUM(x.execs)
			FROM (
				SELECT	p.query_id, execs = SUM(rs.count_executions)
				FROM	sys.query_store_plan AS p
				JOIN	sys.query_store_runtime_stats AS rs ON rs.plan_id = p.plan_id
				JOIN	sys.query_store_query AS q ON q.query_id = p.query_id
				WHERE	q.object_id = 0
				GROUP BY p.query_id
				HAVING	SUM(rs.count_executions) = 1
			) AS x;';

			-- [12] Query Store 힌트 (2022+)
			IF dbo.ufnPerfSectionEnabled(@Section, N'12') = 1
			BEGIN
				IF @Major < 16
					SET @Sql += N'
			PRINT N''=== [12] 건너뜀 : Query Store 힌트는 SQL Server 2022 이상에서만 지원 ==='';';
				ELSE
					SET @Sql += N'
			PRINT N''=== [12] Query Store 힌트 ==='';
			SELECT	[section]	= N''12'',
					h.query_id,
					hint		= h.query_hint_text,
					h.last_query_hint_failure_reason_desc,
					h.query_hint_failure_count,
					h.source_desc
			FROM	sys.query_store_query_hints AS h
			ORDER BY h.query_id;';
			END

			IF @Sql <> N''
				EXEC @ExecInDB @Sql, @Params,
						@TopN = @TopN, @HoursBack = @HoursBack, @BaseFromDays = @BaseFromDays, @BaseToDays = @BaseToDays,
						@CurDays = @CurDays, @SlowdownX = @SlowdownX, @MinAvgMs = @MinAvgMs, @MinExecs = @MinExecs,
						@DaysBack = @DaysBack, @MinPlans = @MinPlans, @ObjectName = @ObjectName,
						@QueryId = @QueryId, @PlanId = @PlanId;
		END

		/*==========================================================================================
		  [13] 관리 프로시저 템플릿 - 텍스트만 반환. 파괴적 작업은 검토 후 수동 실행
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'13') = 1
		BEGIN
			PRINT N'=== [13] 관리 프로시저 템플릿 (실행하지 않음) ===';
			SELECT	[section] = N'13', purpose = t.purpose, impact = t.impact,
					script = REPLACE(REPLACE(REPLACE(t.script, N'{DB}', QUOTENAME(@DatabaseName)),
											 N'{QID}', ISNULL(CAST(@QueryId AS NVARCHAR(20)), N'0')),
									 N'{PID}', ISNULL(CAST(@PlanId AS NVARCHAR(20)), N'0'))
			FROM (VALUES
				(1, N'버퍼 강제 플러시 (@FlushFirst = 1 과 동일)', N'영향 없음',    N'EXEC {DB}.sys.sp_query_store_flush_db;'),
				(2, N'플랜 강제',                                 N'계획 변경',    N'EXEC {DB}.sys.sp_query_store_force_plan @query_id = {QID}, @plan_id = {PID};'),
				(3, N'플랜 강제 해제',                            N'계획 변경',    N'EXEC {DB}.sys.sp_query_store_unforce_plan @query_id = {QID}, @plan_id = {PID};'),
				(4, N'힌트 주입 (2022+)',                         N'계획 변경',    N'EXEC {DB}.sys.sp_query_store_set_hints @query_id = {QID}, @query_hints = N''OPTION(RECOMPILE, MAXDOP 1)'';'),
				(5, N'힌트 제거 (2022+)',                         N'계획 변경',    N'EXEC {DB}.sys.sp_query_store_clear_hints @query_id = {QID};'),
				(6, N'특정 쿼리 삭제',                            N'!! 데이터 삭제', N'EXEC {DB}.sys.sp_query_store_remove_query @query_id = {QID};'),
				(7, N'특정 플랜 삭제',                            N'!! 데이터 삭제', N'EXEC {DB}.sys.sp_query_store_remove_plan @plan_id = {PID};'),
				(8, N'플랜 런타임 통계 초기화 (튜닝 전후 비교 시작점)', N'!! 데이터 삭제', N'EXEC {DB}.sys.sp_query_store_reset_exec_stats @plan_id = {PID};'),
				(9, N'전체 초기화 (테스트 시나리오 직전에만)',     N'!! 전체 삭제', N'ALTER DATABASE {DB} SET QUERY_STORE CLEAR;')
			) AS t (seq, purpose, impact, script)
			ORDER BY t.seq;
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
EXEC dbo.uspPerfQueryStore N'WideWorldImporters'
EXEC dbo.uspPerfQueryStore N'WideWorldImporters', N'ALL', @FlushFirst = 1
EXEC dbo.uspPerfQueryStore N'WideWorldImporters', @QueryId = 1, @PlanId = 1
EXEC dbo.uspPerfQueryStore N'WideWorldImporters', N'7', @ObjectName = N'Website.SearchForPeople'
*/
