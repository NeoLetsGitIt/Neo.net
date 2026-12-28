-- [Monitor] 최근 성능 지표를 평소 값과 비교
--   최근 @Hours 시간을, 그 앞 @BaseDays 일의 같은 시간대와 비교해 @Ratio 배 이상 나빠진 것만 돌려준다.
--     WAIT    : 1초당 대기 시간(ms)        IO / QUERY : 1회당 평균 시간(ms)
--     COUNTER : 초당 값                    GAUGE      : 평균값 (Page life expectancy 는 줄어든 것이 나쁜 것)
--   평소에 없던 대기 · 쿼리는 ratio = NULL 로 나온다. 시간이 있는 지표는 구간 합계가 @MinTotalMs 이상일 때만 본다.
--   비교할 기준이 없으면(수집을 시작한 지 하루가 안 됨 등) 빈 결과와 메시지를 돌려준다.
CREATE PROCEDURE [dbo].[uspMonComparePerf]
	@Hours			INT				= 1,		-- 최근 몇 시간을 볼지 (1~24)
	@BaseDays		INT				= 14,		-- 평소 값을 구할 기간
	@Ratio			DECIMAL(5,2)	= 2.0,		-- 몇 배 이상 나빠진 것을 볼지
	@MinTotalMs		BIGINT			= 10000,	-- WAIT / IO / QUERY: 최근 구간의 시간 합계가 이보다 작으면 제외
	@TopN			INT				= 30
AS
BEGIN
	SET NOCOUNT, XACT_ABORT ON;

	--################################################
	DECLARE @INIT_TRANCOUNT			INT = @@TRANCOUNT,
	-- Declare Common Error Variable
			@ERROR_SQL_SUCCESS		INT = 0,
			@ERROR_SQL_EXCEPTION	INT = 1,
			@ERROR_INVALID_PARAM	INT = 2;
	--################################################

	IF ISNULL(@Hours, 0) NOT BETWEEN 1 AND 24 OR ISNULL(@BaseDays, 0) < 1 OR ISNULL(@Ratio, 0) <= 1 OR @MinTotalMs IS NULL OR ISNULL(@TopN, 0) < 1
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. @Hours = 1~24, @BaseDays >= 1, @Ratio > 1, @TopN >= 1', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		DECLARE	@To		DATETIME2(3) = SYSDATETIME();
		DECLARE	@From	DATETIME2(3) = DATEADD(HOUR, -@Hours, @To);

		CREATE TABLE #m
		(
			is_base		BIT				NOT NULL,
			Category	VARCHAR(10)		COLLATE DATABASE_DEFAULT NOT NULL,
			MetricName	NVARCHAR(300)	COLLATE DATABASE_DEFAULT NOT NULL,
			elapsed_sec	DECIMAL(18,3)	NOT NULL,
			cnt			BIGINT			NOT NULL,
			time_ms		BIGINT			NOT NULL,
			avg_amount	DECIMAL(18,3)	NOT NULL,
			PRIMARY KEY (is_base, Category, MetricName)
		);

		INSERT	#m
		SELECT	w.is_base, m.Category, m.MetricName, SUM(m.ElapsedSec), SUM(m.MetricCount), SUM(m.TimeMs), AVG(1.0 * m.Amount)
		FROM	dbo.LogPerfMetric AS m
		CROSS APPLY (SELECT is_base = CAST(IIF(m.CollectTime <= @From, 1, 0) AS BIT)) AS w
		WHERE	m.CollectTime > DATEADD(DAY, -@BaseDays, @From)
		AND		m.CollectTime <= @To
		-- 같은 시간대: @From 과의 차이를 하루로 나눈 나머지가 구간 길이 안
		AND		(w.is_base = 0 OR ((DATEDIFF(MINUTE, @From, m.CollectTime) % 1440) + 1440) % 1440 < @Hours * 60)
		GROUP BY w.is_base, m.Category, m.MetricName;

		DECLARE	@Sec		DECIMAL(18,3) = (SELECT elapsed_sec FROM #m WHERE is_base = 0 AND Category = 'SNAPSHOT'),
				@BaseSec	DECIMAL(18,3) = (SELECT elapsed_sec FROM #m WHERE is_base = 1 AND Category = 'SNAPSHOT');

		IF @Sec IS NULL OR @BaseSec IS NULL
			PRINT N'비교할 수 없습니다: ' + IIF(@Sec IS NULL, N'최근 구간의 수집 기록이 없습니다 (uspMonCollectPerf).', N'평소 값으로 쓸 이전 날짜의 기록이 아직 없습니다.');

		;WITH v AS (
			SELECT	m.is_base, m.Category, m.MetricName, m.cnt, m.time_ms,
					val = CAST(CASE WHEN m.Category = 'WAIT'			THEN 1.0 * m.time_ms / NULLIF(IIF(m.is_base = 1, @BaseSec, @Sec), 0)
									WHEN m.Category IN ('IO', 'QUERY')	THEN 1.0 * m.time_ms / NULLIF(m.cnt, 0)
									WHEN m.Category = 'COUNTER'			THEN 1.0 * m.cnt / NULLIF(IIF(m.is_base = 1, @BaseSec, @Sec), 0)
									ELSE m.avg_amount END AS DECIMAL(18,3))
			FROM	#m AS m
			WHERE	m.Category <> 'SNAPSHOT'
		),
		c AS (
			SELECT	r.Category, r.MetricName, r.cnt, r.time_ms,
					recent_value	= r.val,
					base_value		= b.val,
					ratio			= CAST(IIF(r.MetricName = N'Page life expectancy', b.val / NULLIF(r.val, 0), r.val / NULLIF(b.val, 0)) AS DECIMAL(18,2))
			FROM	v AS r
			LEFT JOIN v AS b ON b.is_base = 1 AND b.Category = r.Category AND b.MetricName = r.MetricName
			WHERE	r.is_base = 0
		)
		SELECT TOP (@TopN)
				category		= c.Category,
				metric_name		= c.MetricName,
				unit			= CASE c.Category WHEN 'WAIT' THEN N'ms/초' WHEN 'COUNTER' THEN N'초당' WHEN 'GAUGE' THEN N'평균' ELSE N'ms/회' END,
				recent_value	= c.recent_value,
				base_value		= c.base_value,
				ratio			= c.ratio,
				recent_count	= c.cnt,
				recent_time_ms	= c.time_ms,
				detail			= (SELECT TOP (1) x.Detail FROM dbo.LogPerfMetric AS x
								   WHERE c.Category = 'QUERY' AND x.CollectTime > @From AND x.Category = 'QUERY' AND x.MetricName = c.MetricName
								   ORDER BY x.CollectTime DESC)
		FROM	c
		WHERE	@Sec > 0
		AND		@BaseSec > 0
		AND		(
					(c.Category IN ('WAIT', 'IO', 'QUERY') AND c.time_ms >= @MinTotalMs AND (c.ratio >= @Ratio OR ISNULL(c.base_value, 0) = 0))
				OR	(c.Category IN ('COUNTER', 'GAUGE') AND (c.ratio >= @Ratio OR (ISNULL(c.base_value, 0) = 0 AND c.recent_value > 0)))
				)
		ORDER BY CASE c.Category WHEN 'WAIT' THEN 1 WHEN 'IO' THEN 2 WHEN 'QUERY' THEN 3 ELSE 4 END, c.time_ms DESC, c.ratio DESC;

		RETURN @ERROR_SQL_SUCCESS;
	END TRY
	BEGIN CATCH
		IF XACT_STATE() <> 0 AND @INIT_TRANCOUNT = 0
			ROLLBACK;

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
EXEC dbo.uspMonComparePerf
EXEC dbo.uspMonComparePerf @Hours = 24, @Ratio = 1.5
*/
