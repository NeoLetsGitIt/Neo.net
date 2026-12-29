-- 화면의 기능은 CommonDB 가 15분마다 모아 둔 기록(dbo.LogPerfMetric)을 비교한다. 그 기록이 없는 서버에서는
-- 서버가 스스로 남기는 Query Store 로 같은 비교를 한다. Query Store 가 켜진 사용자 DB 에서 실행한다. (대기 · I/O · 카운터의 과거 값은 서버에 남지 않아 비교할 수 없다)
DECLARE @Hours		INT				= {{@Hours}};		-- 최근 몇 시간을 볼지
DECLARE @BaseDays	INT				= {{@BaseDays}};	-- 평소 값을 구할 기간
DECLARE @Ratio		DECIMAL(5,2)	= {{@Ratio}};		-- 몇 배 이상 느려진 것을 볼지
DECLARE @MinTotalMs	BIGINT			= {{@MinTotalMs}};	-- 최근 구간의 시간 합계가 이보다 작으면 제외
DECLARE @TopN		INT				= {{@TopN}};

DECLARE @To DATETIMEOFFSET = SYSDATETIMEOFFSET();
DECLARE @From DATETIMEOFFSET = DATEADD(HOUR, -@Hours, @To);

IF NOT EXISTS (SELECT 1 FROM sys.database_query_store_options WHERE actual_state IN (1, 2))
	PRINT N'이 DB 는 Query Store 가 꺼져 있습니다. 켜기: ALTER DATABASE CURRENT SET QUERY_STORE = ON;';

WITH s AS (
	SELECT	is_base = IIF(i.start_time < @From, 1, 0), q.query_hash, q.query_text_id,
			execs = rs.count_executions, total_ms = rs.count_executions * rs.avg_duration / 1000.0
	FROM	sys.query_store_runtime_stats AS rs
	JOIN	sys.query_store_runtime_stats_interval AS i ON i.runtime_stats_interval_id = rs.runtime_stats_interval_id
	JOIN	sys.query_store_plan AS p ON p.plan_id = rs.plan_id
	JOIN	sys.query_store_query AS q ON q.query_id = p.query_id
	WHERE	i.start_time > DATEADD(DAY, -@BaseDays, @From)
	-- 최근 구간이거나, 이전 날짜의 같은 시간대
	AND		(i.start_time >= @From OR ((DATEDIFF(MINUTE, @From, i.start_time) % 1440) + 1440) % 1440 < @Hours * 60)
),
g AS (
	SELECT	query_hash, query_text_id = MAX(query_text_id),
			recent_count	= SUM(IIF(is_base = 0, execs, 0)),
			recent_time_ms	= SUM(IIF(is_base = 0, total_ms, 0)),
			recent_ms		= SUM(IIF(is_base = 0, total_ms, 0)) / NULLIF(SUM(IIF(is_base = 0, execs, 0)), 0),
			base_ms			= SUM(IIF(is_base = 1, total_ms, 0)) / NULLIF(SUM(IIF(is_base = 1, execs, 0)), 0)
	FROM	s
	GROUP BY query_hash
)
SELECT TOP (@TopN)
		g.query_hash,
		recent_ms_per_exec	= CAST(g.recent_ms AS DECIMAL(18,2)),
		base_ms_per_exec	= CAST(g.base_ms AS DECIMAL(18,2)),
		ratio				= CAST(g.recent_ms / NULLIF(g.base_ms, 0) AS DECIMAL(18,2)),	-- NULL = 평소에 없던 쿼리
		g.recent_count,
		recent_time_ms		= CAST(g.recent_time_ms AS DECIMAL(18,0)),
		query_text			= t.query_sql_text
FROM	g
JOIN	sys.query_store_query_text AS t ON t.query_text_id = g.query_text_id
WHERE	g.recent_time_ms >= @MinTotalMs
AND		(g.base_ms IS NULL OR g.recent_ms >= g.base_ms * @Ratio)
ORDER BY g.recent_time_ms DESC;
