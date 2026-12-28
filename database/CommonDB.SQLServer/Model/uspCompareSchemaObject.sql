CREATE PROCEDURE [dbo].[uspCompareSchemaObject]
	@SOURCE_XML		XML(dbo.xsd_Schema),
	@TARGET_XML		XML(dbo.xsd_Schema),
	@ObjectType		TINYINT,
	@DEBUG			BIT		= 0
AS
BEGIN
	SET NOCOUNT, XACT_ABORT ON;

	-- 종류마다 개체 이름을 이루는 요소 (schema_name 다음에 붙는다). idx 는 uspGetSchemaObjectByType 의 번호와 같다
	DECLARE @ObjectTypeList AS TABLE
	(
		[idx]		INT	IDENTITY(1,1),
		[type]		NVARCHAR(128),
		[name1]		NVARCHAR(128),
		[name2]		NVARCHAR(128),
		[name3]		NVARCHAR(128)
	)

	INSERT INTO @ObjectTypeList VALUES
	('TABLE',					'table_name',		NULL,				NULL),
	('TABLE_COLUMN',			'table_name',		'col_name',			NULL),
	('INDEX',					'table_name',		'index_name',		NULL),
	('INDEX_COLUMN',			'table_name',		'index_name',		'index_column_id'),
	('TYPE',					'type_name',		NULL,				NULL),
	('TYPE_COLUMN',				'type_name',		'column_name',		NULL),
	('PROCEDURE',				'procedure_name',	NULL,				NULL),
	('FUNCTION',				'function_name',	NULL,				NULL),
	('SEQUENCE',				'sequence_name',	NULL,				NULL),
	('TRIGGER',					'trigger_name',		NULL,				NULL),
	('SCHEMA',					NULL,				NULL,				NULL),
	('ALIAS_TYPE',				'type_name',		NULL,				NULL),
	('VIEW',					'view_name',		NULL,				NULL),
	('FOREIGN_KEY',				'table_name',		'fk_name',			NULL),
	('CHECK_CONSTRAINT',		'table_name',		'constraint_name',	NULL),
	('XML_SCHEMA_COLLECTION',	'collection_name',	NULL,				NULL),
	('DATABASE_TRIGGER',		'trigger_name',		NULL,				NULL)

	-- 두 문서를 (개체 이름, 속성, 값) 으로 풀어 모든 속성을 비교한다
	DECLARE @SchemaField AS TABLE
	(
		is_target		BIT,
		object_name		NVARCHAR(400),
		field			NVARCHAR(128),
		value			NVARCHAR(MAX),
		INDEX IX_SchemaField NONCLUSTERED (object_name, field, is_target)
	)

	DECLARE @Comparison AS TABLE
	(
		object_type		NVARCHAR(128),
		object_name		NVARCHAR(400),
		difference		VARCHAR(20),		-- SOURCE_ONLY(대상에 없음), TARGET_ONLY(원본에 없음), DIFFERENT(다른 속성마다 한 행)
		field			NVARCHAR(128),
		source_value	NVARCHAR(MAX),
		target_value	NVARCHAR(MAX)
	)

	BEGIN TRY
		DECLARE @TypeName NVARCHAR(128), @Name1 NVARCHAR(128), @Name2 NVARCHAR(128), @Name3 NVARCHAR(128)

		SELECT	@TypeName = type, @Name1 = name1, @Name2 = name2, @Name3 = name3
		FROM	@ObjectTypeList
		WHERE	idx = @ObjectType

		-- 종류 이름을 변수로 찾기 위해 형식 없는 XML 로 바꾼다
		DECLARE @SourceUntyped	XML = CONVERT(XML, CONVERT(NVARCHAR(MAX), @SOURCE_XML))
		DECLARE @TargetUntyped	XML = CONVERT(XML, CONVERT(NVARCHAR(MAX), @TARGET_XML))

		-- SOURCE, TARGET
		INSERT INTO @SchemaField
		SELECT
				DOC.is_target,
				CONCAT_WS(N'.',
					DATA.TAB.value('(schema_name)[1]', 'NVARCHAR(128)'),
					DATA.TAB.value('(*[local-name(.) = sql:variable("@Name1")])[1]', 'NVARCHAR(128)'),
					DATA.TAB.value('(*[local-name(.) = sql:variable("@Name2")])[1]', 'NVARCHAR(128)'),
					DATA.TAB.value('(*[local-name(.) = sql:variable("@Name3")])[1]', 'NVARCHAR(128)')),
				FLD.COL.value('local-name(.)', 'NVARCHAR(128)'),
				FLD.COL.value('.', 'NVARCHAR(MAX)')
		FROM	(VALUES (CONVERT(BIT, 0), @SourceUntyped), (CONVERT(BIT, 1), @TargetUntyped)) AS DOC(is_target, body)
			CROSS APPLY DOC.body.nodes('/DB_SCHEMA/*/*[local-name(.) = sql:variable("@TypeName")]') AS DATA(TAB)
			CROSS APPLY DATA.TAB.nodes('*') AS FLD(COL)

		-- 비교하지 않는 속성: DB 마다 다른 번호, 열의 순서(테이블 타입은 순서가 뜻이 있어 비교), INDEX 에서 보는 PK 이름
		DELETE FROM @SchemaField
		WHERE	field IN ('object_id', 'index_id')
			OR	(field = 'column_id' AND @TypeName <> 'TYPE_COLUMN')
			OR	(field = 'pk_name' AND @TypeName = 'TABLE')

		IF (@DEBUG = 1) SELECT * FROM @SchemaField


		-- COMPARE: 한쪽에만 있는 개체
		INSERT INTO @Comparison
		SELECT	@TypeName, object_name, IIF(MIN(CONVERT(INT, is_target)) = 0, 'SOURCE_ONLY', 'TARGET_ONLY'), NULL, NULL, NULL
		FROM	@SchemaField
		GROUP BY object_name
		HAVING	MIN(CONVERT(INT, is_target)) = MAX(CONVERT(INT, is_target))

		-- COMPARE: 양쪽에 있고 속성이 다른 개체. 글자까지 같으면 느린 정리 함수를 부르지 않는다
		INSERT INTO @Comparison
		SELECT	@TypeName,
				ISNULL(SRC.object_name, TGT.object_name),
				'DIFFERENT',
				ISNULL(SRC.field, TGT.field),
				SRC.value,
				TGT.value
		FROM	(SELECT * FROM @SchemaField WHERE is_target = 0) AS SRC
			FULL JOIN
				(SELECT * FROM @SchemaField WHERE is_target = 1) AS TGT
			ON	SRC.object_name = TGT.object_name
				AND SRC.field = TGT.field
		WHERE	CASE
					WHEN SRC.value = TGT.value THEN 0
					WHEN dbo.ufnModifySourceString(SRC.value) = dbo.ufnModifySourceString(TGT.value) THEN 0
					ELSE 1
				END = 1
			AND NOT EXISTS (SELECT 1 FROM @Comparison AS CMP WHERE CMP.object_name = ISNULL(SRC.object_name, TGT.object_name))


		-- RESULT
		IF EXISTS (SELECT TOP 1 1 FROM @Comparison)
			SELECT	ISNULL(
						@SOURCE_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)'), 
						@TARGET_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)')
					) AS 'Catalog Name', 
					*
			FROM	@Comparison
			ORDER BY object_name, field

		-- 다른 개체 수
		RETURN (SELECT COUNT(DISTINCT object_name) FROM @Comparison)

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


EXEC uspCompareSchemaObject
		@SOURCE_XML,
		@TARGET_XML,
		9,
		0
*/