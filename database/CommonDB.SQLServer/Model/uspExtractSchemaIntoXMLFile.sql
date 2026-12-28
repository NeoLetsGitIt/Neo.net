CREATE PROCEDURE [dbo].[uspExtractSchemaIntoXMLFile]
	@CatalogName		NVARCHAR(MAX),
	@FilePath			NVARCHAR(MAX),
	@DEBUG				BIT	= 0
AS 
BEGIN 
	SET NOCOUNT, XACT_ABORT ON;

	BEGIN TRY

		IF ISNULL(@CatalogName, N'') = N'' OR ISNULL(@FilePath, N'') = N'' OR CHARINDEX(N'"', @CatalogName + @FilePath) > 0
			RAISERROR(N'@CatalogName 과 @FilePath(따옴표 없이) 가 필요합니다.', 16, 1);

		DECLARE @SQLCmd NVARCHAR(4000)
		SET @SQLCmd = 
			N'bcp ' +
			N'"EXEC ' + QUOTENAME(DB_NAME()) + N'.[dbo].[uspGetSchemaFromDB] ' + 
				N'N''' + REPLACE(@CatalogName, N'''', N'''''') + N''', NULL, @SelectAsXML=1' + 
			N'" ' +
			N'queryout "' +
				@FilePath + N'\' + @CatalogName + N'.xml"' +
			N' -w -T -S "' + @@SERVERNAME + N'"'

		IF (@DEBUG = 1) SELECT @SQLCmd AS 'Command to execute' 

		IF NOT EXISTS (SELECT 1 FROM sys.configurations WHERE name = N'xp_cmdshell' AND value_in_use = 1)
			RAISERROR(N'xp_cmdshell 이 꺼져 있어 bcp 를 실행할 수 없습니다. 켜는 방법은 이 파일 끝을 참고하세요.', 16, 1);

		-- xp_cmdshell
		DECLARE @Output TABLE (line_no INT IDENTITY(1,1), line NVARCHAR(4000));
		DECLARE @rc INT, @Message NVARCHAR(MAX);

		INSERT @Output (line) EXEC @rc = master.sys.xp_cmdshell @SQLCmd;

		SELECT	@Message = STRING_AGG(CAST(line AS NVARCHAR(MAX)), NCHAR(10)) WITHIN GROUP (ORDER BY line_no)
		FROM	@Output
		WHERE	line IS NOT NULL;

		IF @rc <> 0 OR EXISTS (SELECT 1 FROM @Output WHERE line LIKE N'%SQLState%')		-- bcp 는 실패하면 0 이 아닌 값을 돌려준다
		BEGIN
			SET @Message = LEFT(ISNULL(@Message, N''), 1800);
			RAISERROR(N'bcp 실패: %s', 16, 1, @Message);
		END

		SELECT @Message AS output

	END TRY
	BEGIN CATCH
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
	END CATCH
END 
GO 

/* TEST CODE
	EXEC uspExtractSchemaIntoXMLFile
		'CommonDB',
		'D:\'
*/

/* -- xp_cmdshell 활성화
SELECT value FROM sys.configurations WHERE name = 'xp_cmdshell'
--Value Column : 1(활성화) 0(비활성화)
EXEC sp_configure 'show advanced options', 1
GO

RECONFIGURE
GO

EXEC sp_configure 'xp_cmdshell', 1
GO

RECONFIGURE
GO
*/