-- [Transfer] 이전 데이터 파일(JSON 문서)을 읽어 dbo.TransferData 에 저장 (OPENROWSET BULK)
--   파일은 uspTransferExportFile(bcp -w, UTF-16) 이 쓴 것 또는 같은 형식의 UTF-8 파일. 앞의 BOM 은 무시한다.
--   저장한 뒤 uspTransferImport @TransferNo 로 가져온다.
--   파일은 Windows 인증이면 호출한 Windows 계정으로, SQL 인증이면 SQL Server 서비스 계정으로 연다 (그 계정이 읽을 수 있는 경로여야 한다).
--   uspTransferExportFile(bcp)은 서비스 계정으로 쓰므로 두 계정이 모두 접근할 수 있는 폴더를 쓴다.
--   실행 계정에 ADMINISTER BULK OPERATIONS 권한이 필요하다.
--   반환: 0 성공, 1 예외, 2 잘못된 인자 / JSON 아님, 4 이미 저장된 transfer_no
CREATE PROCEDURE [dbo].[uspTransferImportFile]
	@TransferNo		BIGINT,
	@FilePath		NVARCHAR(400),
	@FileEncoding	VARCHAR(10)		= 'UTF-16',		-- 'UTF-16' / 'UTF-8'
	@RuleSet		NVARCHAR(100)	= NULL,			-- 기록용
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

	SET @FilePath = LTRIM(RTRIM(@FilePath));
	SET @FileEncoding = UPPER(@FileEncoding);

	IF @TransferNo IS NULL OR ISNULL(@FilePath, N'') = N'' OR @FileEncoding NOT IN ('UTF-16', 'UTF-8')
	BEGIN
		RAISERROR(N'@TransferNo, @FilePath 와 @FileEncoding(UTF-16 / UTF-8) 이 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF @Overwrite = 0 AND EXISTS (SELECT 1 FROM dbo.TransferData WHERE transfer_no = @TransferNo)
	BEGIN
		RAISERROR(N'이미 저장된 이전 데이터가 있습니다 (@Overwrite = 1 로 교체): transfer_no %I64d', 16, 1, @TransferNo);
		RETURN @ERROR_ALREADY_EXISTS;
	END

	BEGIN TRY
		DECLARE @Json NVARCHAR(MAX), @Blob VARBINARY(MAX), @rc INT,
				@Sql NVARCHAR(MAX) = N'SELECT @Blob = BulkColumn FROM OPENROWSET(BULK N''' + REPLACE(@FilePath, N'''', N'''''') + N''', SINGLE_BLOB) AS f;';

		EXEC sys.sp_executesql @Sql, N'@Blob VARBINARY(MAX) OUTPUT', @Blob OUTPUT;

		IF @FileEncoding = 'UTF-16'
			SET @Json = CAST(IIF(LEFT(@Blob, 2) = 0xFFFE, SUBSTRING(@Blob, 3, DATALENGTH(@Blob)), @Blob) AS NVARCHAR(MAX));
		ELSE
			SET @Json = CAST(CAST(IIF(LEFT(@Blob, 3) = 0xEFBBBF, SUBSTRING(@Blob, 4, DATALENGTH(@Blob)), @Blob) AS VARCHAR(MAX)) COLLATE Latin1_General_100_CI_AS_SC_UTF8 AS NVARCHAR(MAX));

		SET @Json = LTRIM(RTRIM(REPLACE(REPLACE(@Json, NCHAR(13), N''), NCHAR(10), N'')));

		IF ISJSON(@Json) = 0
		BEGIN
			DECLARE @Head NVARCHAR(100) = LEFT(@Json, 100);
			RAISERROR(N'파일 내용이 JSON 이 아닙니다 (인코딩 확인: %s): %s', 16, 1, @FileEncoding, @Head);
		END

		EXEC @rc = dbo.uspTransferSaveData @TransferNo, @Json, @RuleSet, @Overwrite;

		RETURN @rc;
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

		SET @ERROR_MESSAGE = N'[' + @FilePath + N'] ' + @ERROR_MESSAGE;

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
EXEC dbo.uspTransferImportFile 1, N'D:\Transfer\1.json'
EXEC dbo.uspTransferImport N'CHARACTER', @TransferNo = 1
*/
