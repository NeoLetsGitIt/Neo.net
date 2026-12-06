CREATE PROCEDURE [dbo].[uspGetSchemaFromDB]
	@CatalogName		NVARCHAR(MAX),
	@OutputXML			XML(dbo.xsd_Schema)	OUTPUT,
	@SelectAsXML		BIT = 0,
	@DEBUG				BIT = 0
	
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


	DECLARE @SQL_BY_OBJECT_TYPE TABLE
	(
		[object_name]	TINYINT,
		[query]			NVARCHAR(MAX)
	)

	DECLARE @ObjectTypeList AS TABLE
	(
		[idx]		INT	IDENTITY(1,1),
		[type]		NVARCHAR(MAX)
	)

	INSERT INTO @ObjectTypeList VALUES
	('TABLE'),
	('TABLE_COLUMN'),
	('INDEX'),
	('INDEX_COLUMN'),
	('TYPE'),
	('TYPE_COLUMN'),
	('PROCEDURE'),
	('FUNCTION'),
	('SEQUENCE'),
	('TRIGGER'),
	('SCHEMA'),
	('ALIAS_TYPE'),
	('VIEW'),
	('FOREIGN_KEY'),
	('CHECK_CONSTRAINT'),
	('XML_SCHEMA_COLLECTION'),
	('DATABASE_TRIGGER')


	DECLARE @FullXML XML(dbo.xsd_Schema) = '<?xml version="1.0" encoding="utf-16"?>
		<DB_SCHEMA catalog="' + @CatalogName + '" />
		'

	DECLARE @PartXML XML

	BEGIN TRY
		DECLARE @PROCESS_IDX INT = 1

		WHILE (@PROCESS_IDX <= (SELECT COUNT(*) FROM @ObjectTypeList))
		BEGIN
			-- 이전 종류의 결과가 남아 있으면 중복 삽입되므로 매번 비운다
			SET @PartXML = NULL

			-- 형식화된(xsd_Schema) 변수로 바로 받으면 XSD 검증 오류가 프로시저 반환 시점에 나서
			-- TRY/CATCH 로 잡히지 않고 배치가 조용히 끝난다. 형식 없는 변수로 받은 뒤 아래 modify 에서 검증한다.
			EXEC uspGetSchemaObjectByType
					@CatalogName,
					@PROCESS_IDX,
					@OutputAsXML = 1,
					@OutputXML = @PartXML OUTPUT

			IF (@DEBUG = 1) SELECT @PROCESS_IDX AS ' PROCESS_IDX', @PartXML AS 'OUTPUT_XML'

			IF @PartXML IS NOT NULL
				SET @FullXML.modify('insert sql:variable("@PartXML") as last into (/DB_SCHEMA)[1]') ;
			
			SET @PROCESS_IDX = @PROCESS_IDX + 1
		END 
			
		IF @SelectAsXML = 1
			SELECT @FullXML 
			--SELECT CONVERT(NVARCHAR(MAX) , @FullXML, 1)
			--SELECT CAST(@FullXML AS NVARCHAR(MAX))
			--SELECT @FullXML.value('.', 'NVARCHAR(MAX)')

		SET @OutputXML = @FullXML

		RETURN @ERROR_SQL_SUCCESS;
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
DECLARE @OutputXML XML(dbo.xsd_Schema)

EXEC uspGetSchemaFromDB
	N'CommonDB',
	@OutputXML OUTPUT,
	@SelectAsXML = 1

SELECT @OutputXML
*/