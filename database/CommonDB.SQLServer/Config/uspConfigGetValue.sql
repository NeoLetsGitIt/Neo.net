-- [Config] 경로 하나의 값 조회 (서버에 적용되는 값 = 지역 우선, 없으면 전역)
--   값 노드면 그 값, json(객체) 노드면 그 아래 전체를 JSON 문자열로 조립해서 돌려준다 ('/' = 문서 전체).
--   등록되지 않은 호스트는 전역 설정을 받는다.
--   경로가 없으면 오류 없이 @Value = NULL, RETURN 3.
--   비밀(secret) 값은 @RevealSecrets = 1 이 아니면 NULL (객체 JSON 안에서는 null) — @ValueType 은 'secret'.
--   반환: 0 성공, 1 예외, 2 잘못된 인자, 3 경로 없음, 5 채널 모호 (@Channel 지정 필요)
CREATE PROCEDURE [dbo].[uspConfigGetValue]
	@ServerType		TINYINT,
	@ConfigPath		NVARCHAR(700),
	@Value			NVARCHAR(MAX)	= NULL OUTPUT,
	@HostName		NVARCHAR(100)	= NULL,		-- NULL / '*' = 전역
	@Channel		NVARCHAR(100)	= NULL,		-- NULL = 경로가 있는 채널 (둘 이상이면 오류)
	@ValueType		VARCHAR(10)		= NULL OUTPUT,
	@RevealSecrets	BIT				= 0			-- 1 = 비밀 값도 그대로 (서버 내부 · 워커 전용, API 는 넘기지 않는다)
AS
BEGIN
	SET NOCOUNT, XACT_ABORT ON;

	--################################################
	DECLARE @INIT_TRANCOUNT			INT = @@TRANCOUNT,
	-- Declare Common Error Variable
			@ERROR_SQL_SUCCESS		INT = 0,
			@ERROR_SQL_EXCEPTION	INT = 1,
			@ERROR_INVALID_PARAM	INT = 2,
	-- Declare User Error Variable
			@ERROR_NOT_FOUND		INT = 3,
			@ERROR_AMBIGUOUS		INT = 5;
	--################################################

	DECLARE @Id INT, @Cnt INT, @Chan NVARCHAR(100), @Type TINYINT;

	SELECT @Value = NULL, @ValueType = NULL;

	IF @ConfigPath IS NULL OR LEFT(@ConfigPath, 1) <> N'/'
	BEGIN
		RAISERROR(N'@ConfigPath 는 ''/'' 로 시작해야 합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	SELECT	@Cnt = COUNT(*), @Id = MAX(config_server_id), @ServerType = ISNULL(@ServerType, MAX(server_type))
	FROM	dbo.ufnConfigServer(@HostName, @ServerType);
	IF @Cnt > 1 OR @ServerType IS NULL
	BEGIN
		RAISERROR(N'@ServerType 이 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	SET @Id = ISNULL(@Id, 0);		-- 미등록 호스트 → 전역

	SET @Cnt = 0;
	SELECT	@Cnt = COUNT(*) OVER (), @Chan = channel, @Type = [type], @Value = [value], @ValueType = type_desc
	FROM	dbo.ufnConfigEffective(@Id, @ServerType, @Channel)
	WHERE	full_key = @ConfigPath;

	IF @Cnt > 1
	BEGIN
		SELECT @Value = NULL, @ValueType = NULL;
		RAISERROR(N'여러 채널에 같은 경로가 있습니다. @Channel 을 지정하세요: %s', 16, 1, @ConfigPath);
		RETURN @ERROR_AMBIGUOUS;
	END

	BEGIN TRY
		INSERT dbo.LogConfigRequest (config_server_id, server_type, channel, config_path, procedure_name)
		VALUES (@Id, @ServerType, ISNULL(@Chan, @Channel), @ConfigPath, OBJECT_NAME(@@PROCID));

		IF @Cnt = 0
		BEGIN
			PRINT N'설정 경로가 없습니다: ' + @ConfigPath;
			RETURN @ERROR_NOT_FOUND;
		END

		-- json(객체) 노드: 하위 노드를 가장 깊은 곳부터 한 단계씩 객체 문자열로 조립한다 (재귀 함수 없이)
		--   키와 string 값은 STRING_ESCAPE, number / bool / list 는 원문, null 은 null. 순서는 ordinal(원본 JSON 순서).
		IF @Type = 5
		BEGIN
			DECLARE @Prefix NVARCHAR(701) = IIF(@ConfigPath = N'/', N'/', @ConfigPath + N'/'), @Depth INT, @MinDepth INT;

			CREATE TABLE #t
			(
				full_key	NVARCHAR(700)	COLLATE Latin1_General_100_BIN2 NOT NULL,
				parent_key	NVARCHAR(700)	COLLATE Latin1_General_100_BIN2 NULL,
				depth		INT				NOT NULL,
				[key]		NVARCHAR(200)	COLLATE DATABASE_DEFAULT NOT NULL,
				[type]		TINYINT			NOT NULL,
				[value]		NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL,
				ordinal		INT				NOT NULL,
				json		NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL
			);
			CREATE INDEX IX_t_parent ON #t (parent_key);

			INSERT	#t (full_key, parent_key, depth, [key], [type], [value], ordinal)
			SELECT	full_key, parent_key, depth, [key], [type], [value], ordinal
			FROM	dbo.ufnConfigEffective(@Id, @ServerType, @Chan)
			WHERE	full_key = @ConfigPath OR LEFT(full_key, LEN(@Prefix)) = @Prefix;

			SELECT @Depth = MAX(depth), @MinDepth = MIN(depth) FROM #t;

			WHILE @Depth >= @MinDepth
			BEGIN
				UPDATE	p
				SET		json = N'{' + ISNULL(
							(SELECT	STRING_AGG(CAST(N'"' + STRING_ESCAPE(c.[key], 'json') + N'":'
										+ CASE c.[type]
											  WHEN 5 THEN ISNULL(c.json, N'{}')
											  WHEN 1 THEN N'"' + STRING_ESCAPE(ISNULL(c.[value], N''), 'json') + N'"'
											  WHEN 0 THEN N'null'
											  WHEN 6 THEN IIF(@RevealSecrets = 1, N'"' + STRING_ESCAPE(ISNULL(c.[value], N''), 'json') + N'"', N'null')
											  ELSE ISNULL(c.[value], N'null')
										  END AS NVARCHAR(MAX)), N',') WITHIN GROUP (ORDER BY c.ordinal, c.full_key)
							 FROM	#t AS c
							 WHERE	c.parent_key = p.full_key), N'') + N'}'
				FROM	#t AS p
				WHERE	p.depth = @Depth
				AND		p.[type] = 5;

				SET @Depth -= 1;
			END

			SELECT @Value = json FROM #t WHERE full_key = @ConfigPath;
		END
		ELSE IF @Type = 6 AND ISNULL(@RevealSecrets, 0) = 0
			SET @Value = NULL;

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
DECLARE @v NVARCHAR(MAX), @t VARCHAR(10);
EXEC dbo.uspConfigGetValue 1, N'/db/port', @v OUTPUT, N'GAME-01', @ValueType = @t OUTPUT; SELECT @v, @t;
EXEC dbo.uspConfigGetValue 1, N'/', @v OUTPUT, N'GAME-01', N'config'; SELECT @v;		-- 문서 전체 JSON
*/
