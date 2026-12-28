-- [Transfer] 이전 후 원본 정리 (원본 DB 에서 옮긴 데이터 삭제 / MERGE 테이블 초기화)
--   참조되는 테이블의 키를 모두 모은 다음(query_reffer) process_idx 의 역순(참조하는 쪽부터)으로 query_clean 을 실행한다 — 외래 키가 있어도 지워진다.
--     INSERT-BY-* / DELETE : DELETE,  MERGE : init_list 대로 (NULL = 그대로, DELETE, UPDATE)
--   @Keys / @OwnerKey / @Options 는 uspTransferExport 에 준 값과 같아야 한다.
--   전체를 한 트랜잭션으로 처리한다. @Debug = 1 이면 지울(바꿀) 행 수만 보여주고 쓰지 않는다.
--   반환: 0 성공, 1 예외, 2 잘못된 인자, 3 쿼리 없음
CREATE PROCEDURE [dbo].[uspTransferClean]
	@RuleSet		NVARCHAR(100),
	@OwnerKey		BIGINT			= NULL,
	@Keys			NVARCHAR(MAX)	= NULL,
	@Options		NVARCHAR(4000)	= NULL,
	@Debug			BIT				= 0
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

	DECLARE @Db SYSNAME, @Table NVARCHAR(300);

	SELECT TOP (1) @Db = database_name FROM dbo.TransferMetaData WHERE rule_set = @RuleSet;
	IF @Db IS NULL
	BEGIN
		RAISERROR(N'만들어진 이전 쿼리가 없습니다. uspTransferBuildMetaData 를 먼저 실행하세요: %s', 16, 1, @RuleSet);
		RETURN @ERROR_NOT_FOUND;
	END
	IF @OwnerKey IS NULL AND NULLIF(LTRIM(RTRIM(@Keys)), N'') IS NULL
	BEGIN
		RAISERROR(N'@OwnerKey 나 @Keys 중 하나는 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF @Options IS NOT NULL AND ISJSON(@Options) = 0
	BEGIN
		RAISERROR(N'@Options 는 JSON 이어야 합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	-- 키 목록
	CREATE TABLE #TransferKey (key_value BIGINT NOT NULL PRIMARY KEY);
	CREATE TABLE #TransferRefKey (table_name NVARCHAR(300) COLLATE DATABASE_DEFAULT NOT NULL, key_value BIGINT NOT NULL, PRIMARY KEY (table_name, key_value));

	IF NULLIF(LTRIM(RTRIM(@Keys)), N'') IS NOT NULL
	BEGIN
		SELECT	k = LTRIM(RTRIM(v)), key_value = TRY_CAST(LTRIM(RTRIM(v)) AS BIGINT)
		INTO	#k
		FROM	(SELECT v = value FROM OPENJSON(IIF(ISJSON(@Keys) = 1, @Keys, N'[]'))
				 UNION ALL
				 SELECT value FROM STRING_SPLIT(IIF(ISJSON(@Keys) = 1, N'', @Keys), N',')) AS s
		WHERE	LTRIM(RTRIM(v)) <> N'';

		IF NOT EXISTS (SELECT 1 FROM #k) OR EXISTS (SELECT 1 FROM #k WHERE key_value IS NULL)
		BEGIN
			RAISERROR(N'@Keys 는 정수 목록이어야 합니다 (JSON 배열 또는 쉼표 목록): %s', 16, 1, @Keys);
			RETURN @ERROR_INVALID_PARAM;
		END

		INSERT #TransferKey (key_value) SELECT DISTINCT key_value FROM #k;
	END

	BEGIN TRY
		CREATE TABLE #res
		(
			process_idx		INT				NOT NULL,
			data_key		NVARCHAR(300)	COLLATE DATABASE_DEFAULT NOT NULL,
			execute_type	VARCHAR(30)		COLLATE DATABASE_DEFAULT NOT NULL,
			action			VARCHAR(10)		COLLATE DATABASE_DEFAULT NULL,
			reffer_keys		INT				NULL,
			affected_rows	INT				NULL
		);

		DECLARE	@Exec NVARCHAR(400) = QUOTENAME(@Db) + N'.sys.sp_executesql',
				@Params NVARCHAR(400) = N'@OwnerKey BIGINT, @NewOwnerKey BIGINT, @Options NVARCHAR(4000), @JsonData NVARCHAR(MAX), @JsonOut NVARCHAR(MAX) OUTPUT, @RowCount INT OUTPUT',
				@Idx INT, @DataKey NVARCHAR(300), @Type VARCHAR(30), @QReffer NVARCHAR(MAX), @QClean NVARCHAR(MAX),
				@Out NVARCHAR(MAX), @Cnt INT, @RefCnt INT;

		IF @Debug = 0 AND @INIT_TRANCOUNT = 0
			BEGIN TRANSACTION;

		-- 1) 참조 키: 지우기 전에 부모부터 모두 모은다
		DECLARE r CURSOR LOCAL STATIC FORWARD_ONLY FOR
			SELECT process_idx, data_key, execute_type, query_reffer
			FROM dbo.TransferMetaData
			WHERE rule_set = @RuleSet AND query_reffer IS NOT NULL
			ORDER BY process_idx;
		OPEN r;
		FETCH NEXT FROM r INTO @Idx, @DataKey, @Type, @QReffer;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			SELECT @Table = @DataKey, @RefCnt = NULL;

			EXEC @Exec @QReffer, @Params, @OwnerKey, NULL, @Options, NULL, @Out OUTPUT, @RefCnt OUTPUT;

			INSERT #res VALUES (@Idx, @DataKey, @Type, NULL, @RefCnt, NULL);

			FETCH NEXT FROM r INTO @Idx, @DataKey, @Type, @QReffer;
		END
		CLOSE r;
		DEALLOCATE r;

		-- 2) 정리: 참조하는 쪽(자식)부터
		DECLARE c CURSOR LOCAL STATIC FORWARD_ONLY FOR
			SELECT process_idx, data_key, execute_type, IIF(@Debug = 1, query_clean_check, query_clean)
			FROM dbo.TransferMetaData
			WHERE rule_set = @RuleSet AND query_clean IS NOT NULL
			ORDER BY process_idx DESC;
		OPEN c;
		FETCH NEXT FROM c INTO @Idx, @DataKey, @Type, @QClean;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			SELECT @Table = @DataKey, @Cnt = NULL, @RefCnt = NULL;

			IF @QClean IS NOT NULL
				EXEC @Exec @QClean, @Params, @OwnerKey, NULL, @Options, NULL, @Out OUTPUT, @Cnt OUTPUT;

			SELECT @RefCnt = reffer_keys FROM #res WHERE process_idx = @Idx;
			DELETE #res WHERE process_idx = @Idx;
			INSERT #res VALUES (@Idx, @DataKey, @Type,
				CASE WHEN @QClean IS NULL THEN NULL
					 WHEN @Type = 'MERGE' AND (SELECT query_clean FROM dbo.TransferMetaData WHERE rule_set = @RuleSet AND process_idx = @Idx) LIKE N'UPDATE %' THEN 'UPDATE'
					 ELSE 'DELETE' END,
				@RefCnt, @Cnt);

			FETCH NEXT FROM c INTO @Idx, @DataKey, @Type, @QClean;
		END
		CLOSE c;
		DEALLOCATE c;
		SET @Table = NULL;

		IF @Debug = 0 AND @INIT_TRANCOUNT = 0
			COMMIT TRANSACTION;

		SELECT	mode = IIF(@Debug = 1, 'CHECK', 'CLEAN'), process_idx, data_key, execute_type, action, reffer_keys,
				affected_rows		-- CHECK: 대상 행 수 / CLEAN: 지우거나 바꾼 행 수
		FROM	#res
		ORDER BY process_idx;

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

		IF @Table IS NOT NULL
			SET @ERROR_MESSAGE = N'[' + @Table + N'] ' + @ERROR_MESSAGE;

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
EXEC dbo.uspTransferClean N'CHARACTER', @OwnerKey = 1001, @Keys = N'[5001,5002]', @Debug = 1		-- 대상 행 수만
EXEC dbo.uspTransferClean N'CHARACTER', @OwnerKey = 1001, @Keys = N'[5001,5002]'
*/
