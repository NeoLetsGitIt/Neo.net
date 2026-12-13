-- [Transfer] 이전 데이터 내보내기 (원본 DB → JSON)
--   dbo.TransferMetaData 의 query_export 를 process_idx 순서로 실행한다 (참조되는 테이블의 키를 먼저 모은다).
--   @Keys     : INSERT-BY-KEY / DELETE 규칙의 키 목록. JSON 배열 '[1,2]' 또는 쉼표 목록 '1,2'
--   @OwnerKey : INSERT-BY-OWNER / MERGE 규칙의 키
--   @Options  : 규칙의 and 조건에서 쓰는 JSON 객체 (예: '{"MoveSkin":1}' → and="JSON_VALUE(@Options,'$.MoveSkin') = '1'")
--   결과 문서 @Json : { "data_key": [ 행, ... ], ... }  (같은 테이블의 여러 규칙 결과는 한 배열로 합친다. 행이 없는 테이블은 빠진다)
--   @Save = 1 이면 dbo.TransferData 에 @TransferNo 로 저장한다 (테이블마다 1행). 이미 있으면 @Overwrite = 1 일 때만 교체.
--   @Debug = 1 이면 규칙별 결과를 보여주고 저장하지 않는다.
--   반환: 0 성공, 1 예외, 2 잘못된 인자, 3 쿼리 없음(uspTransferBuildMetaData 필요), 4 이미 저장된 transfer_no
CREATE PROCEDURE [dbo].[uspTransferExport]
	@RuleSet		NVARCHAR(100),
	@OwnerKey		BIGINT			= NULL,
	@Keys			NVARCHAR(MAX)	= NULL,
	@Options		NVARCHAR(4000)	= NULL,
	@TransferNo		BIGINT			= NULL,
	@Save			BIT				= 1,
	@Overwrite		BIT				= 0,
	@Json			NVARCHAR(MAX)	= NULL OUTPUT,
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
			@ERROR_NOT_FOUND		INT = 3,
			@ERROR_ALREADY_EXISTS	INT = 4;
	--################################################

	DECLARE @Db SYSNAME, @Table NVARCHAR(300);

	SET @Json = NULL;
	SET @Save = IIF(@Debug = 1, 0, @Save);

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
	IF @Save = 1 AND @TransferNo IS NULL
	BEGIN
		RAISERROR(N'@Save = 1 이면 @TransferNo 가 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF @Save = 1 AND @Overwrite = 0 AND EXISTS (SELECT 1 FROM dbo.TransferData WHERE transfer_no = @TransferNo)
	BEGIN
		RAISERROR(N'이미 저장된 이전 데이터가 있습니다 (@Overwrite = 1 로 교체): transfer_no %I64d', 16, 1, @TransferNo);
		RETURN @ERROR_ALREADY_EXISTS;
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
		CREATE TABLE #out
		(
			process_idx		INT				NOT NULL,
			data_key		NVARCHAR(300)	COLLATE DATABASE_DEFAULT NOT NULL,
			execute_type	VARCHAR(30)		COLLATE DATABASE_DEFAULT NOT NULL,
			row_count		INT				NOT NULL,
			reffer_keys		INT				NULL,
			json_data		NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL
		);

		DECLARE	@Exec NVARCHAR(400) = QUOTENAME(@Db) + N'.sys.sp_executesql',
				@Params NVARCHAR(400) = N'@OwnerKey BIGINT, @NewOwnerKey BIGINT, @Options NVARCHAR(4000), @JsonData NVARCHAR(MAX), @JsonOut NVARCHAR(MAX) OUTPUT, @RowCount INT OUTPUT',
				@Idx INT, @DataKey NVARCHAR(300), @Type VARCHAR(30), @QExport NVARCHAR(MAX), @QReffer NVARCHAR(MAX),
				@Out NVARCHAR(MAX), @Cnt INT, @RefCnt INT;

		DECLARE c CURSOR LOCAL FAST_FORWARD FOR
			SELECT process_idx, data_key, execute_type, query_export, query_reffer
			FROM dbo.TransferMetaData
			WHERE rule_set = @RuleSet AND (query_export IS NOT NULL OR query_reffer IS NOT NULL)
			ORDER BY process_idx;
		OPEN c;
		FETCH NEXT FROM c INTO @Idx, @DataKey, @Type, @QExport, @QReffer;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			SELECT @Table = @DataKey, @Out = NULL, @Cnt = 0, @RefCnt = NULL;

			IF @QExport IS NOT NULL
			BEGIN
				EXEC @Exec @QExport, @Params, @OwnerKey, NULL, @Options, NULL, @Out OUTPUT, @Cnt OUTPUT;
				SET @Cnt = IIF(@Out IS NULL, 0, (SELECT COUNT(*) FROM OPENJSON(@Out)));
			END

			IF @QReffer IS NOT NULL
				EXEC @Exec @QReffer, @Params, @OwnerKey, NULL, @Options, NULL, NULL, @RefCnt OUTPUT;

			INSERT #out VALUES (@Idx, @DataKey, @Type, @Cnt, @RefCnt, @Out);

			FETCH NEXT FROM c INTO @Idx, @DataKey, @Type, @QExport, @QReffer;
		END
		CLOSE c;
		DEALLOCATE c;
		SET @Table = NULL;

		-- 테이블(data_key)별로 합친 행 배열 → 문서
		SELECT	data_key,
				seq			= MIN(process_idx),
				row_count	= SUM(row_count),
				json_data	= N'[' + STRING_AGG(CAST(SUBSTRING(json_data, 2, LEN(json_data) - 2) AS NVARCHAR(MAX)), N',') WITHIN GROUP (ORDER BY process_idx) + N']'
		INTO	#agg
		FROM	#out
		WHERE	json_data IS NOT NULL
		GROUP BY data_key;

		SELECT	@Json = N'{' + ISNULL(STRING_AGG(CAST(N'"' + STRING_ESCAPE(data_key, 'json') + N'":' + json_data AS NVARCHAR(MAX)), N',') WITHIN GROUP (ORDER BY seq), N'') + N'}'
		FROM	#agg;

		IF @Debug = 1
		BEGIN
			SELECT	o.process_idx, o.data_key, o.execute_type, o.row_count, o.reffer_keys,
					json_length = LEN(o.json_data), o.json_data
			FROM	#out AS o
			ORDER BY o.process_idx;

			SELECT	rule_set = @RuleSet, owner_key = @OwnerKey, keys = (SELECT COUNT(*) FROM #TransferKey),
					tables = (SELECT COUNT(*) FROM #agg), total_rows = (SELECT ISNULL(SUM(row_count), 0) FROM #agg),
					json_length = LEN(@Json), json = @Json;

			RETURN @ERROR_SQL_SUCCESS;
		END

		IF @Save = 1
		BEGIN
			IF @INIT_TRANCOUNT = 0
				BEGIN TRANSACTION;

			DELETE dbo.TransferData WHERE transfer_no = @TransferNo;

			INSERT	dbo.TransferData (transfer_no, seq_no, rule_set, data_key, row_count, json_data)
			SELECT	@TransferNo, ROW_NUMBER() OVER (ORDER BY seq), @RuleSet, data_key, row_count, json_data
			FROM	#agg;

			IF @INIT_TRANCOUNT = 0
				COMMIT TRANSACTION;
		END

		SELECT	transfer_no = IIF(@Save = 1, @TransferNo, NULL), data_key, row_count
		FROM	#agg
		ORDER BY seq;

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
EXEC dbo.uspTransferExport N'CHARACTER', @OwnerKey = 1001, @Keys = N'[5001,5002]', @Debug = 1		-- 확인만
EXEC dbo.uspTransferExport N'CHARACTER', @OwnerKey = 1001, @Keys = N'5001,5002', @TransferNo = 1
DECLARE @j NVARCHAR(MAX); EXEC dbo.uspTransferExport N'COPY', @Keys = N'5001', @Save = 0, @Json = @j OUTPUT; SELECT @j
*/
