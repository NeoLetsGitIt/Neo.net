CREATE PROCEDURE [dbo].[uspExtractSchemaIntoXMLFile]
	@CatalogName		NVARCHAR(MAX),
	@FilePath			NVARCHAR(MAX),
	@DEBUG				BIT	= 0
AS 
BEGIN 
	SET NOCOUNT, XACT_ABORT ON;

	BEGIN TRY

		DECLARE @SQLCmd VARCHAR(500)
		SET @SQLCmd = 
			'bcp ' +
			'"EXEC [' + DB_NAME() + '].[dbo].[uspGetSchemaFromDB] ' + 
				'''' + @CatalogName + ''', NULL, @SelectAsXML=1' + 
			'" ' +
			'queryout ' +
				@FilePath + '\' + @CatalogName + '.xml' +
			' -w -T -S' + @@SERVERNAME

		IF (@DEBUG = 1) SELECT @SQLCmd AS 'Command to execute' 

		-- xp_cmdshell
		EXECUTE master..xp_cmdshell @SQLCmd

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