CREATE PROCEDURE [dbo].[uspCheckSchemaEqualityByXML]
	@SOURCE_XML		XML(dbo.xsd_Schema),
	@TARGET_XML		XML(dbo.xsd_Schema), 
	@DEBUG			BIT = 0
AS 
BEGIN 
	SET NOCOUNT, XACT_ABORT ON;

	--################################################ 
	DECLARE @INIT_TRANCOUNT			INT = @@TRANCOUNT,
	-- Declare Common Error Variable 
		@ERROR_SQL_SUCCESS			INT = 0,
		@ERROR_SQL_EXCEPTION		INT = 1,
		@ERROR_INVALID_PARAM		INT = 2,
	-- Declare User Error Variable 
		@ERROR_NO_DATA				INT = 3,
		@ERROR_EXPORT_DATA			INT = 4,
		@ERROR_INVALID_TYPE			INT = 5;
	---################################################ 

	-- Declare Local Variables 
	-- OBJECT TYPE 
	DECLARE @ObjectTypeList dbo.UT_OBJECT_TYPE_COUNT
	
	INSERT INTO @ObjectTypelist VALUES
		('TABLE', 0), 
		('TABLE_COLUMN', 0), 
		('INDEX', 0), 
		('INDEX COLUMN', 0),
		('TYPE', 0), 
		('TYPE_COLUMN', 0) , 
		('PROCEDURE', 0),
		('FUNCTION', 0),
		('SEQUENCE', 0),
		('TRIGGER', 0),
		('SCHEMA', 0),
		('ALIAS_TYPE', 0),
		('VIEW', 0),
		('FOREIGN_KEY', 0),
		('CHECK_CONSTRAINT', 0),
		('XML_SCHEMA_COLLECTION', 0),
		('DATABASE_TRIGGER', 0)

	DECLARE @ObjectType		TINYINT = (SELECT MIN(IDX) FROM @ObjectTypeList)
	DECLARE @ResultCount	INT		= 0
	
	BEGIN TRY 
	
		WHILE (@ObjectType <= (SELECT COUNT(*) FROM @ObjectTypeList)) 
		BEGIN 
		
			EXEC @ResultCount = 
					dbo.uspCompareSchemaObject
						@SOURCE_XML, 
						@TARGET_XML,
						@ObjectType, 
						@DEBUG 

			UPDATE	@ObjectTypelist
			SET		ROWS	= @ResultCount
			WHERE	IDX		= @ObjectType 
		
			SET @ObjectType = @ObjectType + 1
		END

		IF EXISTS (SELECT TOP 1 1 FROM @ObjectTypeList WHERE ROWS > 0)
		BEGIN
			SELECT
				ISNULL(
					@SOURCE_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)'), 
					@TARGET_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)')
				) AS 'Catalog Name',
				TYPE AS 'Object Type',
				ROWS AS 'Missmatch Count'
			FROM	@ObjectTypeList
			WHERE	ROWS > 0
		END

		SELECT * FROM @ObjectTypeList

		RETURN (SELECT SUM(ROWS) FROM @ObjectTypelist); 
 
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
DECLARE @SOURCE_XML XML(dbo.xsd_Schema) 

EXEC [uspGetXmlFromFile]
	'CommonDB.xml',
	'D:\Schema_Test',
	@SOURCE_XML OUTPUT

--SELECT @SOURCE_XML


DECLARE @TARGET_XML XML(dbo.xsd_Schema)

EXEC [uspGetXmlFromFile]
	'CommonDB.xml',
	'D:\Schema_Test2',
	@TARGET_XML OUTPUT

--SELECT @TARGET_XML


EXEC uspCheckSchemaEqualityByXML
		@SOURCE_XML,
		@TARGET_XML,
		0
*/