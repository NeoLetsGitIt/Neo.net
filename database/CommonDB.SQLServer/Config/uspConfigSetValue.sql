-- [Config] 경로 하나의 값 변경
--   @HostName NULL / '*' → 전역 값 변경.  @ResetLocal = 1(기본)이면 그 경로의 서버별 지역 값도 지워 모든 서버에 같은 값이 적용된다.
--   @HostName 지정       → 그 서버의 지역 값으로 저장 (전역 노드를 복사해서 덮어씀. 미등록 호스트면 자동 등록).
--   값은 노드 타입에 맞아야 한다:  number = JSON 숫자,  bool = true/false,  list = JSON 배열,  string = 아무 문자열
--   null 노드는 값 모양으로 타입을 정한다 (JSON 리터럴이면 그 타입, 아니면 string).
--   json(객체) 노드는 바꿀 수 없다 → uspConfigImportJson 으로 문서를 다시 등록.
--   비밀(secret, 6) 노드: 값은 아무 문자열. @Secret = 1 이면 비밀로 표시, 0 이면 해제(값 모양으로 타입), NULL 이면 지금 상태 유지.
--     전역에서 표시 · 해제하면 남아 있는 지역 값(@ResetLocal = 0)도 같이 표시 · 해제한다 (해제하면 string).
--     비밀 값은 로그(LogConfigRequest.value)와 결과(old_value / new_value)에 남기지 않는다 (NULL).
--   반환: 0 성공, 1 예외, 2 잘못된 인자, 3 경로 없음, 4 타입 불일치, 5 채널 모호 (@Channel 지정 필요)
CREATE PROCEDURE [dbo].[uspConfigSetValue]
	@ServerType		TINYINT,
	@ConfigPath		NVARCHAR(700),
	@Value			NVARCHAR(MAX),
	@HostName		NVARCHAR(100)	= NULL,		-- NULL / '*' = 전역
	@Channel		NVARCHAR(100)	= NULL,		-- NULL = 경로가 있는 채널 (둘 이상이면 오류)
	@ResetLocal		BIT				= 1,		-- 전역 변경 시 지역 값 제거
	@Secret			BIT				= NULL		-- 1 = 비밀로 표시, 0 = 해제, NULL = 지금 상태 유지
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
			@ERROR_TYPE_MISMATCH	INT = 4,
			@ERROR_AMBIGUOUS		INT = 5;
	--################################################

	DECLARE	@IsGlobal	BIT = IIF(ISNULL(LTRIM(RTRIM(@HostName)), N'') IN (N'', N'*'), 1, 0),
			@Id			INT,
			@Cnt		INT,
			@Chan		NVARCHAR(100),
			@Type		TINYINT,
			@NewType	TINYINT,
			@OldValue	NVARCHAR(MAX),
			@Source		VARCHAR(6),
			@JsonType	TINYINT;

	IF @ConfigPath IS NULL OR LEFT(@ConfigPath, 1) <> N'/' OR @Value IS NULL
	BEGIN
		RAISERROR(N'@ConfigPath(''/'' 로 시작)와 @Value 가 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	-- 대상 서버 (지역인데 미등록이면 전역 노드만 보고 판단)
	SELECT	@Cnt = COUNT(*), @Id = MAX(config_server_id), @ServerType = ISNULL(@ServerType, MAX(server_type))
	FROM	dbo.ufnConfigServer(@HostName, @ServerType);
	IF @Cnt > 1 OR @ServerType IS NULL
	BEGIN
		RAISERROR(N'@ServerType 이 필요합니다 (호스트가 여러 서버 종류로 등록되어 있거나 전역 변경).', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	SET @Id = IIF(@IsGlobal = 1, 0, @Id);

	-- 대상 노드
	SET @Cnt = 0;
	SELECT	@Cnt = COUNT(*) OVER (), @Chan = channel, @Type = [type], @OldValue = [value], @Source = source
	FROM	dbo.ufnConfigEffective(ISNULL(@Id, 0), @ServerType, @Channel)
	WHERE	full_key = @ConfigPath;

	IF @Cnt = 0
	BEGIN
		RAISERROR(N'설정 경로가 없습니다: %s', 16, 1, @ConfigPath);
		RETURN @ERROR_NOT_FOUND;
	END
	IF @Cnt > 1
	BEGIN
		RAISERROR(N'여러 채널에 같은 경로가 있습니다. @Channel 을 지정하세요: %s', 16, 1, @ConfigPath);
		RETURN @ERROR_AMBIGUOUS;
	END

	-- 값 검증 / 정규화
	IF ISJSON(N'[' + @Value + N']') = 1
		SELECT @JsonType = [type] FROM OPENJSON(N'[' + @Value + N']') WHERE [key] = N'0' AND NOT EXISTS (SELECT 1 FROM OPENJSON(N'[' + @Value + N']') WHERE [key] = N'1');

	SET @NewType = @Type;
	IF @Type = 5
	BEGIN
		RAISERROR(N'json(객체) 노드는 값을 바꿀 수 없습니다. uspConfigImportJson 으로 문서를 다시 등록하세요: %s', 16, 1, @ConfigPath);
		RETURN @ERROR_TYPE_MISMATCH;
	END
	ELSE IF @Secret = 1 OR (@Secret IS NULL AND @Type = 6)
		SET @NewType = 6;
	ELSE IF @Type IN (0, 6)
		SET @NewType = ISNULL(IIF(@JsonType = 5, NULL, @JsonType), 1);
	ELSE IF @Type = 2 AND ISNULL(@JsonType, 255) <> 2
	OR		@Type = 3 AND LOWER(LTRIM(RTRIM(@Value))) NOT IN (N'true', N'false')
	OR		@Type = 4 AND ISNULL(@JsonType, 255) <> 4
	BEGIN
		DECLARE @TypeDesc NVARCHAR(10) = CASE @Type WHEN 2 THEN N'number' WHEN 3 THEN N'bool' ELSE N'list' END;
		RAISERROR(N'값이 노드 타입(%s)에 맞지 않습니다: %s = %s', 16, 1, @TypeDesc, @ConfigPath, @Value);
		RETURN @ERROR_TYPE_MISMATCH;
	END

	SET @Value = CASE WHEN @NewType = 3 THEN LOWER(LTRIM(RTRIM(@Value)))
					  WHEN @NewType IN (0, 2, 4) THEN LTRIM(RTRIM(@Value))
					  ELSE @Value END;

	BEGIN TRY
		DECLARE @LocalReset INT = 0;

		IF @INIT_TRANCOUNT = 0
			BEGIN TRANSACTION;

		IF @IsGlobal = 1
		BEGIN
			UPDATE	dbo.ConfigKeyValue
			SET		[value] = IIF(@NewType = 0, NULL, @Value), [type] = @NewType, updated = SYSUTCDATETIME(), updated_by = SUSER_SNAME()
			WHERE	config_server_id = 0 AND server_type = @ServerType AND channel = @Chan AND full_key = @ConfigPath;

			IF @ResetLocal = 1
			BEGIN
				DELETE	dbo.ConfigKeyValue
				WHERE	config_server_id <> 0 AND server_type = @ServerType AND channel = @Chan AND full_key = @ConfigPath;
				SET @LocalReset = @@ROWCOUNT;
			END
			ELSE IF IIF(@NewType = 6, 1, 0) <> IIF(@Type = 6, 1, 0)
				-- 남아 있는 지역 값도 비밀 표시를 따른다 (가려지지 않은 사본이 남지 않게)
				UPDATE	dbo.ConfigKeyValue
				SET		[type] = IIF(@NewType = 6, 6, 1), updated = SYSUTCDATETIME(), updated_by = SUSER_SNAME()
				WHERE	config_server_id <> 0 AND server_type = @ServerType AND channel = @Chan AND full_key = @ConfigPath
				AND		[type] IN (1, 2, 3, 4, 6);
		END
		ELSE
		BEGIN
			IF @Id IS NULL
				EXEC dbo.uspConfigRegisterServer @HostName, @ServerType, NULL, @Id OUTPUT;

			UPDATE	dbo.ConfigKeyValue
			SET		[value] = IIF(@NewType = 0, NULL, @Value), [type] = @NewType, updated = SYSUTCDATETIME(), updated_by = SUSER_SNAME()
			WHERE	config_server_id = @Id AND server_type = @ServerType AND channel = @Chan AND full_key = @ConfigPath;

			IF @@ROWCOUNT = 0
				INSERT	dbo.ConfigKeyValue (config_server_id, server_type, channel, full_key, parent_key, depth, [key], [type], [value], ordinal)
				SELECT	@Id, server_type, channel, full_key, parent_key, depth, [key], @NewType, IIF(@NewType = 0, NULL, @Value), ordinal
				FROM	dbo.ConfigKeyValue
				WHERE	config_server_id = 0 AND server_type = @ServerType AND channel = @Chan AND full_key = @ConfigPath;
		END

		INSERT dbo.LogConfigRequest (config_server_id, server_type, channel, config_path, procedure_name, [value])
		VALUES (@Id, @ServerType, @Chan, @ConfigPath, OBJECT_NAME(@@PROCID), IIF(6 IN (@Type, @NewType), NULL, @Value));

		IF @INIT_TRANCOUNT = 0
			COMMIT TRANSACTION;

		SELECT	config_server_id	= @Id,
				server_type			= @ServerType,
				channel				= @Chan,
				full_key			= @ConfigPath,
				old_source			= @Source,
				old_value			= IIF(@Type = 6, NULL, @OldValue),
				new_value			= IIF(@NewType IN (0, 6), NULL, @Value),
				type_desc			= CASE @NewType WHEN 0 THEN 'null' WHEN 1 THEN 'string' WHEN 2 THEN 'number' WHEN 3 THEN 'bool' WHEN 4 THEN 'list' WHEN 6 THEN 'secret' END,
				local_reset			= @LocalReset;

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
EXEC dbo.uspConfigSetValue 1, N'/db/port', N'1434'								-- 전역 (지역 값 제거)
EXEC dbo.uspConfigSetValue 1, N'/log/level', N'debug', N'GAME-01'				-- GAME-01 만
*/
