-- [Transfer] 저장된 이전 데이터를 파일로 쓴다 (bcp queryout, UTF-16)
--   dbo.uspTransferGetData @TransferNo 의 결과(json 1행)를 bcp 로 @FilePath 에 쓴다.
--   먼저 uspTransferExport @TransferNo = .. 로 데이터를 저장해 두어야 한다. 파일은 uspTransferImportFile 로 읽는다.
--   @Execute = 0(기본) 이면 실행할 bcp 명령만 돌려준다.
--   실행하려면 xp_cmdshell 이 켜져 있어야 하고, 경로는 SQL Server 서비스 계정이 쓸 수 있는 곳이어야 한다.
--   반환: 0 성공, 1 예외, 2 잘못된 인자, 3 데이터 없음, 5 xp_cmdshell 꺼짐, 6 bcp 실패
CREATE PROCEDURE [dbo].[uspTransferExportFile]
	@TransferNo		BIGINT,
	@FilePath		NVARCHAR(400),			-- 파일 전체 경로 (예: D:\Transfer\1001.json)
	@Execute		BIT				= 0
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
			@ERROR_CMDSHELL_OFF		INT = 5,
			@ERROR_BCP_FAILED		INT = 6;
	--################################################

	SET @FilePath = LTRIM(RTRIM(@FilePath));

	IF @TransferNo IS NULL OR ISNULL(@FilePath, N'') = N'' OR CHARINDEX(N'"', @FilePath) > 0
	BEGIN
		RAISERROR(N'@TransferNo 와 @FilePath(따옴표 없이) 가 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF NOT EXISTS (SELECT 1 FROM dbo.TransferData WHERE transfer_no = @TransferNo)
	BEGIN
		RAISERROR(N'저장된 이전 데이터가 없습니다: transfer_no %I64d', 16, 1, @TransferNo);
		RETURN @ERROR_NOT_FOUND;
	END

	DECLARE @Cmd NVARCHAR(4000) =
		N'bcp "EXEC ' + QUOTENAME(DB_NAME()) + N'.[dbo].[uspTransferGetData] @TransferNo = ' + CAST(@TransferNo AS NVARCHAR(30)) + N'"'
		+ N' queryout "' + @FilePath + N'" -w -T -S "' + @@SERVERNAME + N'"';

	IF @Execute = 0
	BEGIN
		SELECT transfer_no = @TransferNo, file_path = @FilePath, command = @Cmd, executed = 0;
		RETURN @ERROR_SQL_SUCCESS;
	END

	IF NOT EXISTS (SELECT 1 FROM sys.configurations WHERE name = N'xp_cmdshell' AND value_in_use = 1)
	BEGIN
		RAISERROR(N'xp_cmdshell 이 꺼져 있어 bcp 를 실행할 수 없습니다. @Execute = 0 으로 명령을 받아 직접 실행하세요.', 16, 1);
		RETURN @ERROR_CMDSHELL_OFF;
	END

	BEGIN TRY
		DECLARE @Output TABLE (line_no INT IDENTITY(1,1), line NVARCHAR(4000));
		DECLARE @rc INT, @Message NVARCHAR(MAX);

		INSERT @Output (line) EXEC @rc = master.sys.xp_cmdshell @Cmd;

		SELECT @Message = STRING_AGG(CAST(line AS NVARCHAR(MAX)), NCHAR(10)) WITHIN GROUP (ORDER BY line_no) FROM @Output WHERE line IS NOT NULL;

		IF @rc <> 0 OR EXISTS (SELECT 1 FROM @Output WHERE line LIKE N'%SQLState%')		-- bcp 는 실패하면 0 이 아닌 값을 돌려준다 (출력 문구는 언어마다 다름)
		BEGIN
			SET @Message = LEFT(ISNULL(@Message, N''), 1800);
			RAISERROR(N'bcp 실패: %s', 16, 1, @Message);
		END

		SELECT transfer_no = @TransferNo, file_path = @FilePath, command = @Cmd, executed = 1, output = @Message;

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
EXEC dbo.uspTransferExportFile 1, N'D:\Transfer\1.json'					-- 명령만
EXEC dbo.uspTransferExportFile 1, N'D:\Transfer\1.json', @Execute = 1
*/
