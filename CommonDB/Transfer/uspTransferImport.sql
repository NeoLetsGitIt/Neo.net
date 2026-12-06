-- [Transfer] 이전 데이터 가져오기 (JSON → 대상 DB)
--   데이터는 @TransferNo (dbo.TransferData) 또는 @Json 문서({ "data_key": [행...] }) 중 하나로 받는다.
--   테이블(data_key)마다 그 테이블의 import 쿼리 하나를 골라 process_idx 순서로 실행한다.
--     같은 테이블에 규칙이 여럿이면 MERGE > INSERT-BY-REFERRING > INSERT-BY-KEY/OWNER 순으로 고른다.
--   @NewOwnerKey : 규칙의 owner 컬럼(INSERT-BY-OWNER / MERGE 는 key 컬럼)을 이 값으로 바꿔 넣는다 (예: 다른 계정으로 캐릭터 복사)
--   규칙에 없는 테이블의 데이터가 있으면 아무것도 하지 않고 거부한다 (RETURN 4).
--   전체를 한 트랜잭션으로 처리한다. @Debug = 1 이면 JSON 을 읽어 보기만 하고(행 수 확인) 쓰지 않는다.
--   반환: 0 성공, 1 예외, 2 잘못된 인자, 3 쿼리 / 데이터 없음, 4 규칙에 없는 테이블
CREATE PROCEDURE [dbo].[uspTransferImport]
	@RuleSet		NVARCHAR(100),
	@TransferNo		BIGINT			= NULL,
	@Json			NVARCHAR(MAX)	= NULL,
	@NewOwnerKey	BIGINT			= NULL,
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
			@ERROR_NOT_FOUND		INT = 3,
			@ERROR_UNKNOWN_TABLE	INT = 4;
	--################################################

	DECLARE @Db SYSNAME, @Table NVARCHAR(300), @Bad NVARCHAR(MAX);

	SELECT TOP (1) @Db = database_name FROM dbo.TransferMetaData WHERE rule_set = @RuleSet;
	IF @Db IS NULL
	BEGIN
		RAISERROR(N'만들어진 이전 쿼리가 없습니다. uspTransferBuildMetaData 를 먼저 실행하세요: %s', 16, 1, @RuleSet);
		RETURN @ERROR_NOT_FOUND;
	END
	IF (@TransferNo IS NULL AND @Json IS NULL) OR (@TransferNo IS NOT NULL AND @Json IS NOT NULL)
	BEGIN
		RAISERROR(N'@TransferNo 와 @Json 중 하나만 지정하세요.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF @Json IS NOT NULL AND (ISJSON(@Json) = 0 OR LEFT(LTRIM(@Json), 1) <> N'{')
	BEGIN
		RAISERROR(N'@Json 은 { "테이블": [행...] } 형식의 JSON 객체여야 합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF @Options IS NOT NULL AND ISJSON(@Options) = 0
	BEGIN
		RAISERROR(N'@Options 는 JSON 이어야 합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	-- 가져올 데이터
	CREATE TABLE #src
	(
		src_no		INT				IDENTITY(1,1) NOT NULL,
		data_key	NVARCHAR(300)	COLLATE DATABASE_DEFAULT NOT NULL,
		json_data	NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NOT NULL,
		json_rows	INT				NOT NULL
	);

	IF @TransferNo IS NOT NULL
		INSERT	#src (data_key, json_data, json_rows)
		SELECT	data_key, json_data, row_count
		FROM	dbo.TransferData
		WHERE	transfer_no = @TransferNo
		ORDER BY seq_no;
	ELSE
	BEGIN
		SELECT @Bad = STRING_AGG(CAST([key] AS NVARCHAR(MAX)), N', ') FROM OPENJSON(@Json) WHERE [type] <> 4;
		IF @Bad IS NOT NULL
		BEGIN
			RAISERROR(N'@Json 의 값은 행 배열이어야 합니다: %s', 16, 1, @Bad);
			RETURN @ERROR_INVALID_PARAM;
		END

		INSERT	#src (data_key, json_data, json_rows)
		SELECT	j.[key], j.[value], (SELECT COUNT(*) FROM OPENJSON(j.[value]))
		FROM	OPENJSON(@Json) AS j;
	END

	IF NOT EXISTS (SELECT 1 FROM #src)
	BEGIN
		IF @TransferNo IS NOT NULL
		BEGIN
			RAISERROR(N'저장된 이전 데이터가 없습니다: transfer_no %I64d', 16, 1, @TransferNo);
			RETURN @ERROR_NOT_FOUND;
		END
		PRINT N'가져올 데이터가 없습니다 (빈 문서).';
		RETURN @ERROR_SQL_SUCCESS;
	END

	-- 테이블별 import 쿼리
	SELECT	s.src_no, s.data_key, s.json_rows, s.json_data, m.process_idx, m.execute_type, m.query_import, m.query_import_check
	INTO	#job
	FROM	#src AS s
	OUTER APPLY (
		SELECT	TOP (1) t.process_idx, t.execute_type, t.query_import, t.query_import_check
		FROM	dbo.TransferMetaData AS t
		WHERE	t.rule_set = @RuleSet AND t.data_key = s.data_key AND t.query_import IS NOT NULL
		ORDER BY CASE t.execute_type WHEN 'MERGE' THEN 1 WHEN 'INSERT-BY-REFERRING' THEN 2 ELSE 3 END, t.process_idx
	) AS m;

	SELECT @Bad = STRING_AGG(CAST(data_key AS NVARCHAR(MAX)), N', ') FROM #job WHERE query_import IS NULL;
	IF @Bad IS NOT NULL
	BEGIN
		RAISERROR(N'규칙에 없거나 옮기지 않는 테이블의 데이터가 있어 가져오지 않았습니다: %s', 16, 1, @Bad);
		RETURN @ERROR_UNKNOWN_TABLE;
	END

	BEGIN TRY
		DECLARE	@Exec NVARCHAR(400) = QUOTENAME(@Db) + N'.sys.sp_executesql',
				@Params NVARCHAR(400) = N'@OwnerKey BIGINT, @NewOwnerKey BIGINT, @Options NVARCHAR(4000), @JsonData NVARCHAR(MAX), @JsonOut NVARCHAR(MAX) OUTPUT, @RowCount INT OUTPUT',
				@SrcNo INT, @Data NVARCHAR(MAX), @Q NVARCHAR(MAX), @Cnt INT, @Out NVARCHAR(MAX);

		ALTER TABLE #job ADD affected_rows INT NULL;

		IF @Debug = 0 AND @INIT_TRANCOUNT = 0
			BEGIN TRANSACTION;

		DECLARE c CURSOR LOCAL FAST_FORWARD FOR
			SELECT src_no, data_key, json_data, IIF(@Debug = 1, query_import_check, query_import)
			FROM #job
			ORDER BY process_idx, src_no;
		OPEN c;
		FETCH NEXT FROM c INTO @SrcNo, @Table, @Data, @Q;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			SET @Cnt = NULL;
			EXEC @Exec @Q, @Params, NULL, @NewOwnerKey, @Options, @Data, @Out OUTPUT, @Cnt OUTPUT;
			UPDATE #job SET affected_rows = @Cnt WHERE src_no = @SrcNo;

			FETCH NEXT FROM c INTO @SrcNo, @Table, @Data, @Q;
		END
		CLOSE c;
		DEALLOCATE c;
		SET @Table = NULL;

		IF @Debug = 0 AND @INIT_TRANCOUNT = 0
			COMMIT TRANSACTION;

		SELECT	transfer_no = @TransferNo, mode = IIF(@Debug = 1, 'CHECK', 'IMPORT'),
				data_key, execute_type, process_idx, json_rows,
				affected_rows		-- CHECK: JSON 에서 읽은 행 수 / IMPORT: INSERT 또는 MERGE 된 행 수
		FROM	#job
		ORDER BY process_idx, src_no;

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

		SET @ERROR_MESSAGE = N'[' + ISNULL(CAST(@TransferNo AS NVARCHAR(30)) + N'/', N'') + ISNULL(@Table, N'-') + N'] ' + @ERROR_MESSAGE;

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
EXEC dbo.uspTransferImport N'CHARACTER', @TransferNo = 1, @Debug = 1		-- 읽기만
EXEC dbo.uspTransferImport N'CHARACTER', @TransferNo = 1
EXEC dbo.uspTransferImport N'COPY', @Json = N'{"Character":[...]}', @NewOwnerKey = 2002
*/
