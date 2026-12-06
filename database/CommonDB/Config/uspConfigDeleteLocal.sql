-- [Config] 서버별 지역 값 삭제 (→ 전역 값으로 되돌림)
--   @ConfigPath NULL / '/' 이면 그 서버의 지역 값 전부, 아니면 그 경로와 하위 경로만 지운다.
--   반환: 0 성공, 1 예외, 2 잘못된 인자, 3 등록되지 않은 호스트
CREATE PROCEDURE [dbo].[uspConfigDeleteLocal]
	@HostName		NVARCHAR(100),
	@ServerType		TINYINT			= NULL,		-- NULL = 호스트가 한 종류로만 등록되어 있을 때 그 종류
	@ConfigPath		NVARCHAR(700)	= NULL,		-- NULL / '/' = 전체
	@Channel		NVARCHAR(100)	= NULL		-- NULL = 모든 채널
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

	IF ISNULL(LTRIM(RTRIM(@HostName)), N'') IN (N'', N'*') OR (@ConfigPath IS NOT NULL AND LEFT(@ConfigPath, 1) <> N'/')
	BEGIN
		RAISERROR(N'@HostName(전역 * 제외)이 필요하고 @ConfigPath 는 ''/'' 로 시작해야 합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	SELECT	@Cnt = COUNT(*), @Id = MAX(config_server_id), @ServerType = ISNULL(@ServerType, MAX(server_type))
	FROM	dbo.ufnConfigServer(@HostName, @ServerType);
	IF @Cnt = 0
	BEGIN
		RAISERROR(N'등록되지 않은 호스트입니다: %s', 16, 1, @HostName);
		RETURN @ERROR_NOT_FOUND;
	END
	IF @Cnt > 1
	BEGIN
		RAISERROR(N'호스트가 여러 서버 종류로 등록되어 있습니다. @ServerType 을 지정하세요: %s', 16, 1, @HostName);
		RETURN @ERROR_INVALID_PARAM;
	END

	SET @ConfigPath = NULLIF(@ConfigPath, N'/');

	BEGIN TRY
		DECLARE @Deleted INT;

		DELETE	dbo.ConfigKeyValue
		WHERE	config_server_id = @Id
		AND		server_type = @ServerType
		AND		(@Channel IS NULL OR channel = @Channel)
		AND		(@ConfigPath IS NULL
				 OR full_key = @ConfigPath
				 OR LEFT(full_key, LEN(@ConfigPath) + 1) = @ConfigPath + N'/');
		SET @Deleted = @@ROWCOUNT;

		INSERT dbo.LogConfigRequest (config_server_id, server_type, channel, config_path, procedure_name, [value])
		VALUES (@Id, @ServerType, @Channel, ISNULL(@ConfigPath, N'/'), OBJECT_NAME(@@PROCID), CONCAT(N'deleted ', @Deleted));

		SELECT config_server_id = @Id, server_type = @ServerType, deleted_nodes = @Deleted;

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
EXEC dbo.uspConfigDeleteLocal N'GAME-01', 1, N'/log'
*/
