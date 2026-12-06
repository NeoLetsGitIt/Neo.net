-- [Transfer] 이전 데이터 문서(JSON)를 dbo.TransferData 에 저장 (다른 서버에서 받은 데이터 / 파일에서 읽은 데이터)
--   문서 형식: { "data_key": [ 행, ... ], ... }  (uspTransferExport / uspTransferGetData 가 만드는 형식)
--   이미 있는 transfer_no 는 @Overwrite = 1 일 때만 교체한다.
--   저장한 뒤 uspTransferImport @TransferNo 로 가져온다.
--   반환: 0 성공, 1 예외, 2 잘못된 인자, 4 이미 저장된 transfer_no
CREATE PROCEDURE [dbo].[uspTransferSaveData]
	@TransferNo		BIGINT,
	@Json			NVARCHAR(MAX),
	@RuleSet		NVARCHAR(100)	= NULL,		-- 기록용
	@Overwrite		BIT				= 0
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
			@ERROR_ALREADY_EXISTS	INT = 4;
	--################################################

	DECLARE @Bad NVARCHAR(MAX);

	IF @TransferNo IS NULL OR ISJSON(@Json) = 0 OR LEFT(LTRIM(@Json), 1) <> N'{'
	BEGIN
		RAISERROR(N'@TransferNo 와 { "테이블": [행...] } 형식의 @Json 이 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	SELECT @Bad = STRING_AGG(CAST([key] AS NVARCHAR(MAX)), N', ') FROM OPENJSON(@Json) WHERE [type] <> 4 OR LEN([key]) > 300;
	IF @Bad IS NOT NULL
	BEGIN
		RAISERROR(N'값이 행 배열이 아니거나 키가 300자를 넘습니다: %s', 16, 1, @Bad);
		RETURN @ERROR_INVALID_PARAM;
	END

	IF @Overwrite = 0 AND EXISTS (SELECT 1 FROM dbo.TransferData WHERE transfer_no = @TransferNo)
	BEGIN
		RAISERROR(N'이미 저장된 이전 데이터가 있습니다 (@Overwrite = 1 로 교체): transfer_no %I64d', 16, 1, @TransferNo);
		RETURN @ERROR_ALREADY_EXISTS;
	END

	BEGIN TRY
		DECLARE @Deleted INT;

		IF @INIT_TRANCOUNT = 0
			BEGIN TRANSACTION;

		DELETE dbo.TransferData WHERE transfer_no = @TransferNo;
		SET @Deleted = @@ROWCOUNT;

		INSERT	dbo.TransferData (transfer_no, seq_no, rule_set, data_key, row_count, json_data)
		SELECT	@TransferNo, ROW_NUMBER() OVER (ORDER BY (SELECT NULL)), @RuleSet, j.[key],
				(SELECT COUNT(*) FROM OPENJSON(j.[value])), j.[value]
		FROM	OPENJSON(@Json) AS j;

		IF @INIT_TRANCOUNT = 0
			COMMIT TRANSACTION;

		SELECT	transfer_no = @TransferNo, replaced_rows = @Deleted, tables = COUNT(*), total_rows = ISNULL(SUM(row_count), 0)
		FROM	dbo.TransferData
		WHERE	transfer_no = @TransferNo;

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
EXEC dbo.uspTransferSaveData 1, N'{"Character":[{"dbid":5001,"account_dbid":1001}]}', N'CHARACTER'
*/
