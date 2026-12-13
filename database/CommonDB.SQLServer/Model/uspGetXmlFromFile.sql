CREATE PROCEDURE [dbo].[uspGetXmlFromFile]
	@fileName	NVARCHAR(MAX),
	@filePath	NVARCHAR(MAX),
	@XML		XML(dbo.xsd_Schema)	OUTPUT,
	@DEBUG		BIT = 0
AS
BEGIN
	SET NOCOUNT, XACT_ABORT ON;
	
	DECLARE @FILE_READ_SQL NVARCHAR(MAX)
	
	BEGIN TRY
		SET @FILE_READ_SQL = N'
			SET @XML = 
			( 
				SELECT 
					CONVERT(XML, BulkColumn)
				FROM 
					OPENROWSET( 
						BULK ''' + @filePath + '\' + @fileName + ''',
						 SINGLE_BLOB
					) 
				AS BLK 
			)
		'

		IF (@DEBUG = 1) SELECT @FILE_READ_SQL

		EXEC dbo.sp_executesql 
				@FILE_READ_SQL,
				N'@XML XML OUTPUT',
				@XML = @XML OUTPUT 
			
	END TRY 
	BEGIN CATCH
		PRINT('Could not read the file(' + @filePath + '\' + @fileName + ')')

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
DECLARE @SOURCE_XML XML(dbo.xsd_Schema) 

EXEC [uspGetXmlFromFile]
	'CommonDB.xml',
	'D:\Schema_Test',
	@SOURCE_XML OUTPUT

SELECT @SOURCE_XML
*/