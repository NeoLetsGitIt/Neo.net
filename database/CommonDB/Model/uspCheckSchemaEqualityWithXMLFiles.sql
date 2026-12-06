CREATE PROCEDURE [dbo].[uspCheckSchemaEqualityWithXMLFiles]
	@XmlFile1			NVARCHAR(MAX),	-- 'Source\GameDB.xml'
	@XmlFile2			NVARCHAR(MAX),	-- 'Target\GameDB.xml'
	@FilePathRoot		NVARCHAR(MAX)	-- 'D:'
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

	DECLARE @SCHEMA_SOURCE XML(dbo.xsd_Schema) = NULL
	DECLARE @SCHEMA_TARGET XML(dbo.xsd_Schema) = NULL
	
	DECLARE @MissMatchedCount INT = 0 

	BEGIN TRY 
		-- SOURCE DB 
		EXEC dbo.uspGetXmlFromFile
				@XmlFile1,
				@FilePathRoot,
				@SCHEMA_SOURCE OUTPUT 

		--- TARGET DB 
		EXEC dbo.uspGetXmlFromFile
				@XmlFile2,
				@FilePathRoot,
				@SCHEMA_TARGET OUTPUT 


		IF @SCHEMA_SOURCE IS NOT NULL AND @SCHEMA_TARGET IS NOT NULL 
		BEGIN 
		
			EXEC @MissMatchedCount = 
					dbo.uspCheckSchemaEqualityByXML
						@SCHEMA_SOURCE,
						@SCHEMA_TARGET
		END 
		ELSE
		BEGIN
			SET @MissMatchedCount = NULL
		END
		
		-- Catalog 별 불일치 갯수 출력
		SELECT	@MissMatchedCount AS MissMatchedCount,
				@SCHEMA_SOURCE AS SchemaSource,
				@SCHEMA_TARGET AS SchemaTarget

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

DECLARE
	@XmlFile1			NVARCHAR(MAX) = 'Schema_Test\CommonDB.xml',
	@XmlFile2			NVARCHAR(MAX) = 'Schema_Test2\CommonDB.xml',
	@FilePathRoot		NVARCHAR(MAX) = 'D:'

EXEC [uspCheckSchemaEqualityWithXMLFiles]
	@XmlFile1,
	@XmlFile2,
	@FilePathRoot

*/