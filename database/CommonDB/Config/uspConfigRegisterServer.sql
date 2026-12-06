-- [Config] 서버 등록 (있으면 server_no 만 갱신)
--   uspConfigImportJson / uspConfigSetValue 가 처음 보는 호스트에 지역 값을 쓸 때 자동으로 부른다.
CREATE PROCEDURE [dbo].[uspConfigRegisterServer]
	@HostName		NVARCHAR(100),
	@ServerType		TINYINT,
	@ServerNo		INT		= NULL,
	@ConfigServerId	INT		= NULL OUTPUT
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

	SET @HostName = LTRIM(RTRIM(@HostName));
	IF ISNULL(@HostName, N'') IN (N'', N'*') OR @ServerType IS NULL
	BEGIN
		RAISERROR(N'@HostName(전역을 뜻하는 * 제외)과 @ServerType 이 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		SET @ConfigServerId = NULL;

		UPDATE	dbo.ConfigServer WITH (UPDLOCK, HOLDLOCK)
		SET		server_no = ISNULL(@ServerNo, server_no),
				@ConfigServerId = config_server_id
		WHERE	host_name = @HostName
		AND		server_type = @ServerType;

		IF @ConfigServerId IS NULL
		BEGIN
			INSERT dbo.ConfigServer (server_type, host_name, server_no)
			VALUES (@ServerType, @HostName, @ServerNo);
			SET @ConfigServerId = SCOPE_IDENTITY();
		END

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
DECLARE @id INT; EXEC dbo.uspConfigRegisterServer N'GAME-01', 1, 101, @id OUTPUT; SELECT @id
*/
