-- [Config] JSON 설정 문서 등록 (같은 서버/종류/채널의 기존 노드는 통째로 교체)
--   @HostName NULL / '*' → 전역(0) 문서.  그 외 → 그 서버의 지역 문서 (미등록 호스트면 자동 등록).
--   JSON 객체를 깊이 순으로 펼쳐 경로별 노드로 저장한다. 배열은 펼치지 않고 list 값으로 원문 그대로 저장한다.
--   거부하는 입력 (RETURN 2):
--     JSON 객체가 아님 / 빈 키 / '/' 가 들어간 키 / 키 200자·경로 700자 초과 / 깊이 30 초과(depth 컬럼·경로 길이 보호) / 같은 객체 안의 중복 키
--   지역 문서가 전역과 같은 경로에서 객체↔값으로 타입이 다르면 거부한다 (RETURN 4).
--   지금 비밀(secret)인 경로(이 서버 또는 전역)의 값은 다시 등록해도 비밀로 남는다. 비밀이 든 문서는 로그에 원문을 남기지 않는다.
--   전역 문서를 바꾸면 새 전역에 없는 경로(또는 객체↔값 타입이 달라진 경로)의 지역 값은 지운다 (@KeepOrphanLocal = 1 이면 유지).
--   반환: 0 성공, 1 예외, 2 잘못된 인자/JSON, 4 타입 충돌
CREATE PROCEDURE [dbo].[uspConfigImportJson]
	@ServerType			TINYINT,
	@Json				NVARCHAR(MAX),
	@Channel			NVARCHAR(100)	= N'',		-- 설정 파일 구분 (예: 'config', 'config_system')
	@HostName			NVARCHAR(100)	= NULL,		-- NULL / '*' = 전역
	@ServerNo			INT				= NULL,		-- 자동 등록 시 server_no
	@KeepOrphanLocal	BIT				= 0,
	@Debug				BIT				= 0			-- 1 = 펼친 노드를 결과셋으로 보여주고 저장하지 않음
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
			@ERROR_TYPE_CONFLICT	INT = 4;
	--################################################

	DECLARE	@MAX_DEPTH	INT = 30,
			@IsGlobal	BIT = IIF(ISNULL(LTRIM(RTRIM(@HostName)), N'') IN (N'', N'*'), 1, 0),
			@Id			INT,
			@Bad		NVARCHAR(MAX),
			@Depth		INT = 0;

	SET @Channel = ISNULL(@Channel, N'');

	IF @ServerType IS NULL OR ISJSON(@Json) = 0 OR LEFT(LTRIM(@Json), 1) <> N'{'
	BEGIN
		RAISERROR(N'@ServerType 과 JSON 객체({ ... }) 형식의 @Json 이 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	-- 1) JSON 을 깊이 순으로 펼친다
	CREATE TABLE #n
	(
		full_key	NVARCHAR(MAX)	COLLATE Latin1_General_100_BIN2 NOT NULL,
		parent_key	NVARCHAR(MAX)	COLLATE Latin1_General_100_BIN2 NULL,
		depth		INT				NOT NULL,
		[key]		NVARCHAR(MAX)	COLLATE Latin1_General_100_BIN2 NOT NULL,
		[type]		TINYINT			NOT NULL,
		[value]		NVARCHAR(MAX)	NULL,
		raw			NVARCHAR(MAX)	NULL,		-- 객체 노드의 원문 (다음 깊이를 펼칠 때만 사용)
		ordinal		INT				NOT NULL
	);

	INSERT #n VALUES (N'/', NULL, 0, N'', 5, NULL, @Json, 0);

	WHILE @Depth < @MAX_DEPTH AND EXISTS (SELECT 1 FROM #n WHERE depth = @Depth AND [type] = 5)
	BEGIN
		INSERT	#n (full_key, parent_key, depth, [key], [type], [value], raw, ordinal)
		SELECT	IIF(p.full_key = N'/', N'', p.full_key) + N'/' + j.[key],
				p.full_key,
				@Depth + 1,
				j.[key],
				j.[type],
				IIF(j.[type] IN (0, 5), NULL, j.[value]),
				IIF(j.[type] = 5, j.[value], NULL),
				ROW_NUMBER() OVER (PARTITION BY p.full_key ORDER BY (SELECT NULL))		-- OPENJSON 은 문서 순서로 돌려준다
		FROM	#n AS p
		CROSS APPLY OPENJSON(p.raw) AS j
		WHERE	p.depth = @Depth
		AND		p.[type] = 5;

		SET @Depth += 1;
	END

	-- 2) 검증
	SELECT TOP (1) @Bad = full_key FROM #n
	WHERE depth > 0 AND ([key] = N'' OR CHARINDEX(N'/', [key]) > 0 OR LEN([key]) > 200 OR LEN(full_key) > 700)
	ORDER BY depth, full_key;
	IF @Bad IS NOT NULL
	BEGIN
		RAISERROR(N'사용할 수 없는 키입니다 (빈 키, ''/'' 포함, 키 200자 / 경로 700자 초과): %s', 16, 1, @Bad);
		RETURN @ERROR_INVALID_PARAM;
	END

	IF EXISTS (SELECT 1 FROM #n WHERE depth = @MAX_DEPTH AND [type] = 5 AND EXISTS (SELECT 1 FROM OPENJSON(raw)))
	BEGIN
		RAISERROR(N'JSON 깊이가 %d 을 넘습니다.', 16, 1, @MAX_DEPTH);
		RETURN @ERROR_INVALID_PARAM;
	END

	SELECT TOP (1) @Bad = full_key FROM #n GROUP BY full_key HAVING COUNT(*) > 1 ORDER BY full_key;
	IF @Bad IS NOT NULL
	BEGIN
		RAISERROR(N'같은 객체 안에 중복된 키가 있습니다: %s', 16, 1, @Bad);
		RETURN @ERROR_INVALID_PARAM;
	END

	-- 3) 대상 서버
	IF @IsGlobal = 1
		SET @Id = 0;
	ELSE
		SELECT @Id = config_server_id FROM dbo.ufnConfigServer(@HostName, @ServerType);

	-- 지역 문서: 전역과 객체↔값 타입이 다르면 거부
	IF @IsGlobal = 0
	BEGIN
		SELECT	TOP (1) @Bad = n.full_key
		FROM	#n AS n
		JOIN	dbo.ConfigKeyValue AS g
				ON  g.config_server_id = 0 AND g.server_type = @ServerType AND g.channel = @Channel
				AND g.full_key = n.full_key
		WHERE	IIF(n.[type] = 5, 1, 0) <> IIF(g.[type] = 5, 1, 0)
		ORDER BY n.depth, n.full_key;

		IF @Bad IS NOT NULL
		BEGIN
			RAISERROR(N'전역 설정과 객체/값 타입이 다른 경로가 있습니다: %s', 16, 1, @Bad);
			RETURN @ERROR_TYPE_CONFLICT;
		END
	END

	-- 비밀 표시 유지: 지금 이 서버(또는 전역)에서 비밀인 경로의 값 노드는 다시 등록해도 비밀 (JSON 에는 표시할 방법이 없다)
	UPDATE	n
	SET		[type] = 6
	FROM	#n AS n
	WHERE	n.[type] IN (1, 2, 3, 4)
	AND		EXISTS (SELECT 1 FROM dbo.ConfigKeyValue AS k
					WHERE k.config_server_id IN (0, ISNULL(@Id, 0)) AND k.server_type = @ServerType AND k.channel = @Channel
					AND k.full_key = n.full_key AND k.[type] = 6);

	IF @Debug = 1
	BEGIN
		SELECT full_key, parent_key, depth, [key], [type], [value], ordinal FROM #n ORDER BY depth, parent_key, ordinal;
		RETURN @ERROR_SQL_SUCCESS;
	END

	BEGIN TRY
		DECLARE @Deleted INT = 0, @Inserted INT = 0, @Orphans INT = 0;

		IF @INIT_TRANCOUNT = 0
			BEGIN TRANSACTION;

		IF @IsGlobal = 0 AND @Id IS NULL
			EXEC dbo.uspConfigRegisterServer @HostName, @ServerType, @ServerNo, @Id OUTPUT;

		DELETE	dbo.ConfigKeyValue
		WHERE	config_server_id = @Id AND server_type = @ServerType AND channel = @Channel;
		SET @Deleted = @@ROWCOUNT;

		INSERT	dbo.ConfigKeyValue (config_server_id, server_type, channel, full_key, parent_key, depth, [key], [type], [value], ordinal)
		SELECT	@Id, @ServerType, @Channel, full_key, parent_key, depth, [key], [type], [value], ordinal
		FROM	#n;
		SET @Inserted = @@ROWCOUNT;

		IF @IsGlobal = 1 AND @KeepOrphanLocal = 0
		BEGIN
			DELETE	l
			FROM	dbo.ConfigKeyValue AS l
			WHERE	l.config_server_id <> 0
			AND		l.server_type = @ServerType
			AND		l.channel = @Channel
			AND NOT EXISTS (SELECT 1 FROM #n AS n
							WHERE n.full_key = l.full_key AND IIF(n.[type] = 5, 1, 0) = IIF(l.[type] = 5, 1, 0));
			SET @Orphans = @@ROWCOUNT;
		END

		INSERT dbo.LogConfigRequest (config_server_id, server_type, channel, config_path, procedure_name, [value])
		VALUES (@Id, @ServerType, @Channel, N'/', OBJECT_NAME(@@PROCID),
				IIF(EXISTS (SELECT 1 FROM #n WHERE [type] = 6), NULL, @Json));		-- 비밀이 든 문서는 로그에 남기지 않는다

		IF @INIT_TRANCOUNT = 0
			COMMIT TRANSACTION;

		SELECT	config_server_id		= @Id,
				server_type				= @ServerType,
				channel					= @Channel,
				deleted_nodes			= @Deleted,
				inserted_nodes			= @Inserted,
				orphan_local_deleted	= @Orphans;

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
EXEC dbo.uspConfigImportJson 1, N'{"db":{"host":"10.0.0.1","port":1433},"log":{"level":"info","targets":["file","console"]},"debug":false}', N'config'
EXEC dbo.uspConfigImportJson 1, N'{"db":{"host":"10.0.0.9"}}', N'config', N'GAME-01'		-- GAME-01 지역 값
*/
