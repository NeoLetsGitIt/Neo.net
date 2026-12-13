-- [Transfer] 저장된 이전 데이터를 문서(JSON) 하나로 돌려준다: { "data_key": [ 행, ... ], ... }
--   다른 서버로 옮길 때 원본에서 이 문서를 받아 대상에서 uspTransferSaveData 로 저장한다.
--   @ResultSet = 1 이면 결과셋(json 컬럼 1행)으로도 돌려준다 (uspTransferExportFile 의 bcp 가 이 결과셋을 파일로 쓴다).
--   반환: 0 성공, 1 예외, 2 잘못된 인자, 3 데이터 없음
CREATE PROCEDURE [dbo].[uspTransferGetData]
	@TransferNo		BIGINT,
	@Json			NVARCHAR(MAX)	= NULL OUTPUT,
	@ResultSet		BIT				= 1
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

	SET @Json = NULL;

	IF @TransferNo IS NULL
	BEGIN
		RAISERROR(N'@TransferNo 가 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF NOT EXISTS (SELECT 1 FROM dbo.TransferData WHERE transfer_no = @TransferNo)
	BEGIN
		RAISERROR(N'저장된 이전 데이터가 없습니다: transfer_no %I64d', 16, 1, @TransferNo);
		RETURN @ERROR_NOT_FOUND;
	END

	BEGIN TRY
		SELECT	@Json = N'{' + STRING_AGG(CAST(N'"' + STRING_ESCAPE(data_key, 'json') + N'":' + json_data AS NVARCHAR(MAX)), N',') WITHIN GROUP (ORDER BY seq_no) + N'}'
		FROM	dbo.TransferData
		WHERE	transfer_no = @TransferNo;

		IF @ResultSet = 1
			SELECT json = @Json;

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
DECLARE @j NVARCHAR(MAX); EXEC dbo.uspTransferGetData 1, @j OUTPUT, 0; SELECT @j
*/
