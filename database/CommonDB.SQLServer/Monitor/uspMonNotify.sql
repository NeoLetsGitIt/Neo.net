-- [Monitor] 점검 결과를 메일로 알림 (Database Mail)
--   @Mode = 'ALERT' : 마지막 점검에서 위험(@MinSeverity 이상)인 것 중 @RepeatHours 안에 알리지 않은 것만 보낸다. 없으면 보내지 않는다.
--   @Mode = 'DAILY' : 마지막 점검의 문제 전체와 평소보다 나빠진 성능 지표를 보낸다. 이상이 없어도 보낸다 (메일이 안 오면 점검이 멈춘 것).
--   @Execute = 0 (기본) 이면 보내지 않고 제목과 본문만 돌려준다.
--   마지막 점검이 @StaleHours 보다 오래됐으면 점검이 멈춘 것으로 보고 그 사실을 알린다.
--   ※ Database Mail 이 켜져 있고 프로필이 있어야 한다. 메일은 대기열에 넣는 것까지 확인한다 (배달 결과는 msdb.dbo.sysmail_event_log).
CREATE PROCEDURE [dbo].[uspMonNotify]
	@Recipients		NVARCHAR(MAX),				-- 받는 사람 (여러 명은 ; 로 구분)
	@Mode			VARCHAR(10)		= 'ALERT',	-- ALERT / DAILY
	@ProfileName	SYSNAME			= NULL,		-- NULL = 기본 프로필
	@MinSeverity	TINYINT			= 2,		-- ALERT: 2 = 위험만, 1 = 주의 포함
	@RepeatHours	INT				= 24,		-- ALERT: 같은 문제를 다시 알리는 간격
	@StaleHours		INT				= 2,
	@Execute		BIT				= 0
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

	SET @Mode = UPPER(@Mode);
	IF ISNULL(LTRIM(@Recipients), N'') = N'' OR ISNULL(@Mode, '') NOT IN ('ALERT', 'DAILY') OR ISNULL(@MinSeverity, 0) NOT IN (1, 2)
	OR ISNULL(@RepeatHours, 0) < 1 OR ISNULL(@StaleHours, 0) < 1
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. @Recipients 필요, @Mode = ALERT/DAILY, @MinSeverity = 1/2, 시간은 1 이상', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		DECLARE	@RunId		UNIQUEIDENTIFIER,
				@CheckTime	DATETIME2(3),
				@Now		DATETIME2(3) = SYSDATETIME(),
				@Server		NVARCHAR(128) = CONVERT(NVARCHAR(128), SERVERPROPERTY('ServerName')),
				@Stale		BIT,
				@Crit		INT,
				@Warn		INT,
				@Subject	NVARCHAR(255),
				@Body		NVARCHAR(MAX);

		SELECT TOP (1) @RunId = RunID, @CheckTime = CheckTime FROM dbo.LogHealthCheck WHERE CheckCode <> 'MONITOR' ORDER BY CheckTime DESC, HealthCheckID DESC;
		SET @Stale = IIF(@CheckTime IS NULL OR @CheckTime < DATEADD(HOUR, -@StaleHours, @Now), 1, 0);

		DECLARE @Send TABLE (HealthCheckID BIGINT PRIMARY KEY, CheckCode VARCHAR(20), TargetName NVARCHAR(400), Severity TINYINT, Verdict NVARCHAR(400));
		INSERT	@Send
		SELECT	h.HealthCheckID, h.CheckCode, h.TargetName, h.Severity, h.Verdict
		FROM	dbo.LogHealthCheck AS h
		WHERE	h.RunID = @RunId
		AND		h.Severity >= IIF(@Mode = 'DAILY', 1, @MinSeverity)
		AND		(@Mode = 'DAILY' OR NOT EXISTS (
					SELECT	1
					FROM	dbo.LogHealthCheck AS p
					WHERE	p.CheckCode = h.CheckCode
					AND		p.TargetName = h.TargetName
					AND		p.Severity >= h.Severity
					AND		p.NotifiedTime > DATEADD(HOUR, -@RepeatHours, @Now)));

		SELECT @Crit = ISNULL(SUM(IIF(Severity = 2, 1, 0)), 0), @Warn = ISNULL(SUM(IIF(Severity = 1, 1, 0)), 0) FROM @Send;

		IF @Mode = 'ALERT' AND @Crit + @Warn = 0
		AND (@Stale = 0 OR EXISTS (SELECT 1 FROM dbo.LogHealthCheck WHERE CheckCode = 'MONITOR' AND NotifiedTime > DATEADD(HOUR, -@RepeatHours, @Now)))
		BEGIN
			SELECT mode = @Mode, sent = CAST(0 AS BIT), subject = CAST(NULL AS NVARCHAR(255)), body = CAST(NULL AS NVARCHAR(MAX)), note = N'새로 알릴 문제가 없습니다.';
			RETURN @ERROR_SQL_SUCCESS;
		END

		SET @Subject = LEFT(N'[' + @Server + N'] ' + IIF(@Mode = 'DAILY', N'DB 일일 보고: ', N'DB 경고: ')
					 + CASE WHEN @Stale = 1 THEN N'상태 점검이 멈춤, ' ELSE N'' END
					 + CASE WHEN @Crit + @Warn = 0 THEN IIF(@Stale = 1, N'새 문제 없음', N'이상 없음')
							ELSE N'위험 ' + CONVERT(NVARCHAR(10), @Crit) + N'건, 주의 ' + CONVERT(NVARCHAR(10), @Warn) + N'건' END, 255);

		-- 값은 FOR XML 이 이스케이프한다
		SET @Body = N'<p>마지막 점검: ' + ISNULL(CONVERT(NVARCHAR(16), @CheckTime, 120), N'기록 없음')
				  + IIF(@Stale = 1, N' <b>(점검이 멈췄습니다. Agent 작업을 확인하세요)</b>', N'') + N'</p>';

		IF @Crit + @Warn > 0
			SET @Body += N'<table border="1" cellpadding="4" cellspacing="0"><tr><th>수준</th><th>항목</th><th>대상</th><th>내용</th></tr>'
				+ CONVERT(NVARCHAR(MAX), (
					SELECT	td = IIF(s.Severity = 2, N'위험', N'주의'), N'', td = s.CheckCode, N'', td = s.TargetName, N'', td = s.Verdict
					FROM	@Send AS s
					ORDER BY s.Severity DESC, s.CheckCode, s.TargetName
					FOR XML PATH('tr'), TYPE))
				+ N'</table>';

		IF @Mode = 'DAILY'
		BEGIN
			CREATE TABLE #perf
			(
				category NVARCHAR(10), metric_name NVARCHAR(300), unit NVARCHAR(20), recent_value DECIMAL(18,3), base_value DECIMAL(18,3),
				ratio DECIMAL(18,2), recent_count BIGINT, recent_time_ms BIGINT, detail NVARCHAR(1000)
			);
			INSERT #perf EXEC dbo.uspMonComparePerf @Hours = 24, @TopN = 15;

			SET @Body += N'<h3>평소보다 2배 이상 나빠진 성능 지표 (최근 24시간)</h3>'
				+ ISNULL(N'<table border="1" cellpadding="4" cellspacing="0"><tr><th>종류</th><th>지표</th><th>단위</th><th>최근</th><th>평소</th><th>배율</th><th>쿼리</th></tr>'
					+ CONVERT(NVARCHAR(MAX), (
						SELECT	td = p.category, N'', td = p.metric_name, N'', td = p.unit, N'', td = p.recent_value, N'',
								td = ISNULL(CONVERT(NVARCHAR(30), p.base_value), N'없음'), N'',
								td = ISNULL(CONVERT(NVARCHAR(30), p.ratio), N'새로 나타남'), N'', td = ISNULL(LEFT(p.detail, 200), N'')
						FROM	#perf AS p
						ORDER BY CASE p.category WHEN 'WAIT' THEN 1 WHEN 'IO' THEN 2 WHEN 'QUERY' THEN 3 ELSE 4 END, p.recent_time_ms DESC
						FOR XML PATH('tr'), TYPE)) + N'</table>',
					IIF(EXISTS (SELECT 1 FROM dbo.LogPerfMetric WHERE Category = 'SNAPSHOT' AND CollectTime < DATEADD(HOUR, -24, @Now)),
						N'<p>없음</p>', N'<p>아직 비교할 이전 기록이 없습니다.</p>'));
		END

		IF @Execute = 1
		BEGIN
			EXEC msdb.dbo.sp_send_dbmail
					@profile_name	= @ProfileName,
					@recipients		= @Recipients,
					@subject		= @Subject,
					@body			= @Body,
					@body_format	= 'HTML';

			UPDATE	h
			SET		NotifiedTime = @Now
			FROM	dbo.LogHealthCheck AS h
			JOIN	@Send AS s ON s.HealthCheckID = h.HealthCheckID;

			-- 점검이 멈춘 것도 @RepeatHours 마다 한 번만 알리도록 남긴다
			IF @Stale = 1
				INSERT dbo.LogHealthCheck (RunID, CheckTime, ServerName, CheckCode, TargetName, Severity, Verdict, NotifiedTime)
				VALUES (NEWID(), @Now, @Server, 'MONITOR', DB_NAME(), 2, N'상태 점검이 멈춤', @Now);
		END

		SELECT mode = @Mode, sent = @Execute, subject = @Subject, body = @Body, note = IIF(@Execute = 1, N'메일 대기열에 넣음', N'미리보기 (@Execute = 1 이면 보냄)');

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
EXEC dbo.uspMonNotify N'dba@example.com'								-- 미리보기
EXEC dbo.uspMonNotify N'dba@example.com', 'DAILY', @Execute = 1
*/
