-- SOURCE(XML) - TARGET(CATALOG) 간 동일성 체크
CREATE PROCEDURE [dbo].[uspCheckSchemaEqualityBetweenXMLandCatalog]
	@SOURCE_DATA_XML		XML(dbo.xsd_Schema),
	@TARGET_CATALOG_NAME	NVARCHAR(MAX),
	@DEBUG					BIT = 0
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
			@ERROR_NO_DATA			INT = 3,
			@ERROR_EXPORT_DATA		INT = 4,
			@ERROR_INVALID_TYPE		INT = 5;
	-- ################################################
	
	-- Declare Local Variables
	DECLARE @TARGET_DATA_XML XML(dbo.xsd_Schema) 

	DECLARE @MISSMATCHED INT 
	
	IF (@TARGET_CATALOG_NAME = '') SELECT @TARGET_CATALOG_NAME = DB_NAME() 
	
	BEGIN TRY

		EXEC [dbo].[uspGetSchemaFromDB]
					@TARGET_CATALOG_NAME, 
					@TARGET_DATA_XML OUTPUT,
					@DEBUG = @DEBUG
					

		EXEC @MISSMATCHED = 
				[dbo].[uspCheckSchemaEqualityByXML]
					@SOURCE_DATA_XML,
					@TARGET_DATA_XML,
					@DEBUG

		RETURN @MISSMATCHED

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

/* TEST CODE
DECLARE @SOURCE_XML XML(dbo.xsd_Schema) 

EXEC [uspGetXmlFromFile]
	'CommonDB.xml',
	'D:\Schema_Test',
	@SOURCE_XML OUTPUT

--SELECT @SOURCE_XML

EXEC uspCheckSchemaEqualityBetweenXMLandCatalog
		@SOURCE_XML,
		'CommonDB',
		0
*/