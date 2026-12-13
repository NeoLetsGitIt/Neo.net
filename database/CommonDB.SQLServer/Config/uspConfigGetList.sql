-- [Config] 경로 아래 설정 목록 조회 (서버에 적용되는 값 = 지역 우선, 없으면 전역)
--   @Recursive = 1 이면 모든 하위 경로, 0 이면 바로 아래 자식만. 경로가 값 노드면 그 한 행.
--   @IncludeObjects = 0 이면 json(객체) 노드는 빼고 값 노드만 보여준다.
--   비밀(secret) 값은 @RevealSecrets = 1 이 아니면 value 가 NULL (type_desc 는 'secret').
--   등록되지 않은 호스트는 전역 설정을 받는다. 경로가 없으면 오류 없이 빈 결과, RETURN 3.
--   결과: channel, full_key, key, type_desc, value, source(global/local), updated, updated_by
CREATE PROCEDURE [dbo].[uspConfigGetList]
	@ServerType		TINYINT,
	@ConfigPath		NVARCHAR(700)	= N'/',
	@HostName		NVARCHAR(100)	= NULL,		-- NULL / '*' = 전역
	@Channel		NVARCHAR(100)	= NULL,		-- NULL = 모든 채널
	@Recursive		BIT				= 1,
	@IncludeObjects	BIT				= 0,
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
			@ERROR_NOT_FOUND		INT = 3;
	--################################################

	DECLARE @Id INT, @Cnt INT;

	SET @ConfigPath = ISNULL(@ConfigPath, N'/');
	IF LEFT(@ConfigPath, 1) <> N'/'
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
	SET @Id = ISNULL(@Id, 0);

	BEGIN TRY
		DECLARE @Prefix NVARCHAR(701) = IIF(@ConfigPath = N'/', N'/', @ConfigPath + N'/');

		INSERT dbo.LogConfigRequest (config_server_id, server_type, channel, config_path, procedure_name)
		VALUES (@Id, @ServerType, @Channel, @ConfigPath, OBJECT_NAME(@@PROCID));

		IF NOT EXISTS (SELECT 1 FROM dbo.ufnConfigEffective(@Id, @ServerType, @Channel) WHERE full_key = @ConfigPath)
		BEGIN
			PRINT N'설정 경로가 없습니다: ' + @ConfigPath;
			RETURN @ERROR_NOT_FOUND;
		END

		SELECT	e.channel, e.full_key, e.[key], e.type_desc,
				[value] = IIF(e.[type] = 6 AND ISNULL(@RevealSecrets, 0) = 0, NULL, e.[value]),		-- 비밀 값은 가린다
				e.source, e.updated, e.updated_by
		FROM	dbo.ufnConfigEffective(@Id, @ServerType, @Channel) AS e
		WHERE	(@IncludeObjects = 1 OR e.[type] <> 5)
		AND		(   (e.full_key = @ConfigPath AND (e.[type] <> 5 OR @IncludeObjects = 1))
				 OR (@Recursive = 1 AND LEFT(e.full_key, LEN(@Prefix)) = @Prefix AND e.full_key <> @ConfigPath)
				 OR (@Recursive = 0 AND e.parent_key = @ConfigPath))
		ORDER BY e.channel, e.full_key;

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
EXEC dbo.uspConfigGetList 1, N'/', N'GAME-01', N'config'
EXEC dbo.uspConfigGetList 1, N'/db', @Recursive = 0
*/
