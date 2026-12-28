CREATE PROCEDURE [dbo].[uspCompareSchemaObject]
	@SOURCE_XML		XML(dbo.xsd_Schema),
	@TARGET_XML		XML(dbo.xsd_Schema),
	@ObjectType		TINYINT,
	@DEBUG			BIT		= 0
AS
BEGIN
	SET NOCOUNT, XACT_ABORT ON;

	DECLARE @INIT_TRANCOUNT			INT = @@TRANCOUNT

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

	DECLARE @SourceSchemaTable				dbo.UT_SCHEMA_TABLE
	DECLARE @SourceSchemaTableColumn		dbo.UT_SCHEMA_TABLE_COLUMN
	DECLARE @SourceSchemaIndexColumn		dbo.UT_SCHEMA_INDEX_COLUMN
	DECLARE @SourceSchemaUserType			dbo.UT_SCHEMA_USER_TYPE
	DECLARE @SourceSchemaProcedure			dbo.UT_SCHEMA_PROCEDURE
	DECLARE @SourceSchemaFunction			dbo.UT_SCHEMA_FUNCTION
	DECLARE @SourceSchemaTrigger			dbo.UT_SCHEMA_TRIGGER

	DECLARE @TargetSchemaTable				dbo.UT_SCHEMA_TABLE
	DECLARE @TargetSchemaTableColumn		dbo.UT_SCHEMA_TABLE_COLUMN
	DECLARE @TargetSchemaIndexColumn		dbo.UT_SCHEMA_INDEX_COLUMN
	DECLARE @TargetSchemaUserType			dbo.UT_SCHEMA_USER_TYPE
	DECLARE @TargetSchemaProcedure			dbo.UT_SCHEMA_PROCEDURE
	DECLARE @TargetSchemaFunction			dbo.UT_SCHEMA_FUNCTION
	DECLARE @TargetSchemaTrigger			dbo.UT_SCHEMA_TRIGGER

	DECLARE @ComparisonSchemaTable			dbo.UT_SCHEMA_TABLE_COMPARISON
	DECLARE @ComparisonSchemaTableColumn	dbo.UT_SCHEMA_TABLE_COLUMN_COMPARISON
	DECLARE @ComparisonSchemaIndexColumn	dbo.UT_SCHEMA_INDEX_COLUMN_COMPARISON
	DECLARE @ComparisonSchemaUserType		dbo.UT_SCHEMA_USER_TYPE_COMPARISON
	DECLARE @ComparisonSchemaProcedure		dbo.UT_SCHEMA_PROCEDURE_COMPARISON
	DECLARE @ComparisonSchemaFunction		dbo.UT_SCHEMA_FUNCTION_COMPARISON
	DECLARE @ComparisonSchemaTrigger		dbo.UT_SCHEMA_TRIGGER_COMPARISON

	-- INDEX, TYPE_COLUMN, SEQUENCE 와 11 ~ 17 은 (개체 이름, 속성, 값) 으로 풀어 모든 속성을 한 방식으로 비교한다
	DECLARE @SchemaField AS TABLE
	(
		is_target		BIT,
		object_name		NVARCHAR(400),
		field			NVARCHAR(128),
		value			NVARCHAR(MAX),
		INDEX IX_SchemaField NONCLUSTERED (object_name, field, is_target)
	)

	DECLARE @ComparisonSchemaField AS TABLE
	(
		object_type		NVARCHAR(128),
		object_name		NVARCHAR(400),
		difference		VARCHAR(20),		-- SOURCE_ONLY(대상에 없음), TARGET_ONLY(원본에 없음), DIFFERENT(다른 속성마다 한 행)
		field			NVARCHAR(128),
		source_value	NVARCHAR(MAX),
		target_value	NVARCHAR(MAX)
	)


	BEGIN TRY
		-- 1.TABLE
		IF @ObjectType = (SELECT idx FROM @ObjectTypeList WHERE type = 'TABLE')
		BEGIN
			-- SOURCE
			INSERT INTO @SourceSchemaTable
			SELECT
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('table_name', 'NVARCHAR(MAX)') AS [table_name],
					DATA.TAB.value('pk_name', 'NVARCHAR(MAX)') AS [pk_name]
			FROM	@SOURCE_XML.nodes('/DB_SCHEMA/TABLE_LIST/TABLE') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @SourceSchemaTable


			-- TARGET
			INSERT INTO @TargetSchemaTable
			SELECT
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('table_name', 'NVARCHAR(MAX)') AS [table_name],
					DATA.TAB.value('pk_name', 'NVARCHAR(MAX)') AS [pk_name]
			FROM	@TARGET_XML.nodes('/DB_SCHEMA/TABLE_LIST/TABLE') DATA(TAB)

			IF (@DEBUG = 1) SELECT * FROM @SourceSchemaTable


			-- COMPARE
			INSERT INTO @ComparisonSchemaTable
			SELECT	ISNULL(SRC.schema_name, TGT.schema_name) AS schema_name,
					ISNULL(SRC.table_name, TGT.table_name) AS table_name,
					SRC.object_id AS source_object_id,
					SRC.table_name AS source_table_name,
					TGT.object_id AS target_object_id,
					TGT.table_name AS target_table_name
			FROM	@SourceSchemaTable AS SRC
				FULL JOIN
					@TargetSchemaTable AS TGT
				ON	SRC.schema_name = TGT.schema_name
					AND SRC.table_name = TGT.table_name
			WHERE SRC.table_name IS NULL OR TGT.table_name IS NULL

			-- RESULT
			IF EXISTS (SELECT TOP 1 1 FROM @ComparisonSchemaTable)
				SELECT	ISNULL(
							@SOURCE_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)'), 
							@TARGET_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)')
						) AS 'Catalog Name', 
						*
				FROM	@ComparisonSchemaTable
		END
		-- 2.TABLE_COLUMN
		ELSE IF @ObjectType = (SELECT idx FROM @ObjectTypeList WHERE type = 'TABLE_COLUMN')
		BEGIN
			-- SOURCE
			INSERT INTO @SourceSchemaTableColumn
			SELECT 
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('table_name', 'NVARCHAR(MAX)') AS [table_name],
					DATA.TAB.value('column_id', 'INT') AS [column_id], 
					DATA.TAB.value('col_name' , 'NVARCHAR(MAX)' ) AS [col_name], 
					DATA.TAB.value('col_type' , 'NVARCHAR(MAX)') AS [col_type], 
					DATA.TAB.value('max_length', 'INT') AS [max_length], 
					DATA.TAB.value('is_nullable', 'BIT') AS [is_nullable], 
					DATA.TAB.value('is_identity', 'BIT') AS [is_identity], 
					DATA.TAB.value('dft_name', 'NVARCHAR(MAX)') AS [dft_name] 
			FROM	@SOURCE_XML.nodes('/DB_SCHEMA/TABLE_COLUMN_LIST/TABLE_COLUMN') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @SourceSchemaTableColumn


			-- TARGET
			INSERT INTO @TargetSchemaTableColumn
			SELECT 
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('table_name', 'NVARCHAR(MAX)') AS [table_name],
					DATA.TAB.value('column_id', 'INT') AS [column_id], 
					DATA.TAB.value('col_name' , 'NVARCHAR(MAX)' ) AS [col_name], 
					DATA.TAB.value('col_type' , 'NVARCHAR(MAX)') AS [col_type], 
					DATA.TAB.value('max_length', 'INT') AS [max_length], 
					DATA.TAB.value('is_nullable', 'BIT') AS [is_nullable], 
					DATA.TAB.value('is_identity', 'BIT') AS [is_identity], 
					DATA.TAB.value('dft_name', 'NVARCHAR(MAX)') AS [dft_name] 
			FROM	@TARGET_XML.nodes('/DB_SCHEMA/TABLE_COLUMN_LIST/TABLE_COLUMN') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @TargetSchemaTableColumn


			-- COMPARE
			INSERT INTO @ComparisonSchemaTableColumn
			SELECT	ISNULL(SRC.schema_name, TGT.schema_name) AS [schema_name],
					ISNULL(SRC.table_name, TGT.table_name) AS [table_name],
					ISNULL(SRC.col_name, TGT.col_name) AS [col_name],
					SRC.column_id AS [source_column_id], 
					SRC.col_name AS [source_col_name], 
					SRC.col_type AS [source_col_type], 
					SRC.max_length AS [source_max_length], 
					SRC.is_nullable AS [source_is_nullable], 
					SRC.is_identity AS [source_is_identity], 
					SRC.dft_name AS [source_dft_name], 
					TGT.column_id AS [target_column_id], 
					TGT.col_name AS [target_col_name], 
					TGT.col_type AS [target_col_type], 
					TGT.max_length AS [target_max_length], 
					TGT.is_nullable AS [target_is_nullable], 
					TGT.is_identity AS [target_is_identity],
					TGT.dft_name AS [target_dft_name]
			FROM	@SourceSchemaTableColumn AS SRC
				FULL JOIN
					@TargetSchemaTableColumn AS TGT
				ON	SRC.schema_name = TGT.schema_name
					AND SRC.table_name = TGT.table_name
					AND SRC.col_name = TGT.col_name
			WHERE (SRC.col_name IS NULL OR TGT.col_name IS NULL) 
				OR (SRC.col_type <> TGT.col_type) 
				OR (SRC.max_length <> TGT.max_length) 
				OR (SRC.is_nullable <> TGT.is_nullable) 
				OR (SRC.is_identity <> TGT.is_identity) 
				OR (SRC.dft_name <> TGT.dft_name) 
			--ORDER BY TABLE_NAME, SRC.table_name, TGT.table_name, SRC.column_id, TGT.column_id

			-- RESULT
			IF EXISTS (SELECT TOP 1 1 FROM @ComparisonSchemaTableColumn)
								SELECT	ISNULL(
							@SOURCE_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)'), 
							@TARGET_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)')
						) AS 'Catalog Name', 
						*
				FROM	@ComparisonSchemaTableColumn
		END
		-- 4.INDEX_COLUMN
		ELSE IF @ObjectType = (SELECT idx FROM @ObjectTypeList WHERE type = 'INDEX_COLUMN')
		BEGIN
			-- SOURCE
			INSERT INTO @SourceSchemaIndexColumn
			SELECT 
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('table_name', 'NVARCHAR(MAX)') AS [table_name],
					DATA.TAB.value('index_id', 'INT') AS [index_id],
					DATA.TAB.value('index_name', 'NVARCHAR(MAX)') AS [index_name],
					DATA.TAB.value('column_name', 'NVARCHAR(MAX)') AS [column_name],
					DATA.TAB.value('index_column_id', 'INT') AS [index_column_id],
					DATA.TAB.value('column_id', 'INT') AS [column_id],
					DATA.TAB.value('key_ordinal', 'TINYINT') AS [key_ordinal],
					DATA.TAB.value('is_descending_key', 'BIT') AS [is_descending_key],
					DATA.TAB.value('is_included_column', 'BIT') AS [is_included_column]
			FROM @SOURCE_XML.nodes( '/DB_SCHEMA/INDEX_COLUMN_LIST/INDEX_COLUMN') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @SourceSchemaIndexColumn


			-- TARGET
			INSERT INTO @TargetSchemaIndexColumn
			SELECT 
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('table_name', 'NVARCHAR(MAX)') AS [table_name],
					DATA.TAB.value('index_id', 'INT') AS [index_id],
					DATA.TAB.value('index_name', 'NVARCHAR(MAX)') AS [index_name],
					DATA.TAB.value('column_name', 'NVARCHAR(MAX)') AS [column_name],
					DATA.TAB.value('index_column_id', 'INT') AS [index_column_id],
					DATA.TAB.value('column_id', 'INT') AS [column_id],
					DATA.TAB.value('key_ordinal', 'TINYINT') AS [key_ordinal],
					DATA.TAB.value('is_descending_key', 'BIT') AS [is_descending_key],
					DATA.TAB.value('is_included_column', 'BIT') AS [is_included_column]
			FROM @TARGET_XML.nodes( '/DB_SCHEMA/INDEX_COLUMN_LIST/INDEX_COLUMN') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @TargetSchemaIndexColumn


			-- COMPARE
			INSERT INTO @ComparisonSchemaIndexColumn
			SELECT	ISNULL(SRC.schema_name, TGT.schema_name) AS [schema_name],
					ISNULL(SRC.table_name, TGT.table_name) AS [table_name],
					ISNULL(SRC.index_name, TGT.index_name) AS [index_name],
					ISNULL(SRC.index_column_id, TGT.index_column_id) AS [index_column_id],
					SRC.object_id AS [source_object_id],
					SRC.index_id AS [source_index_id],
					SRC.column_name AS [source_column_name],
					SRC.column_id AS [source_column_id],
					SRC.key_ordinal AS [source_key_ordinal],
					SRC.is_descending_key AS [source_is_descending_key],
					SRC.is_included_column AS [source_is_included_column],
					TGT.object_id AS [target_object_id],
					TGT.index_id AS [target_index_id],
					TGT.column_name AS [target_column_name],
					TGT.column_id AS [target_column_id],
					TGT.key_ordinal AS [target_key_ordinal],
					TGT.is_descending_key AS [target_is_descending_key],
					TGT.is_included_column AS [target_is_included_column]
			FROM	@SourceSchemaIndexColumn AS SRC
				FULL JOIN
					@TargetSchemaIndexColumn AS TGT
				ON	SRC.schema_name = TGT.schema_name
					AND SRC.table_name = TGT.table_name
					AND SRC.index_name = TGT.index_name
					AND SRC.index_column_id = TGT.index_column_id
			WHERE	(ISNULL(SRC.column_name, '') <> ISNULL(TGT.column_name, '')) 
				OR (SRC.key_ordinal <> TGT.key_ordinal) 
				OR (SRC.is_descending_key <> TGT.is_descending_key) 
				OR (SRC.is_included_column <> TGT.is_included_column) 
			--ORDER BY [table_name], SRC.[index_name], TGT.[index_name], SRC.[index_column_id], TGT.[index_column_id]


			-- RESULT
			IF EXISTS (SELECT TOP 1 1 FROM @ComparisonSchemaIndexColumn)
				SELECT	ISNULL(
							@SOURCE_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)'), 
							@TARGET_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)')
						) AS 'Catalog Name', 
						*
				FROM	@ComparisonSchemaIndexColumn

		END
		-- 5.USER-DEFINED TYPE
		ELSE IF @ObjectType = (SELECT idx FROM @ObjectTypeList WHERE type = 'TYPE')
		BEGIN
			-- SOURCE
			INSERT INTO @SourceSchemaUserType
			SELECT
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('type_name', 'NVARCHAR(MAX)') AS [type_name]
			FROM	@SOURCE_XML.nodes('/DB_SCHEMA/TYPE_LIST/TYPE') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @SourceSchemaUserType


			-- TARGET
			INSERT INTO @TargetSchemaUserType
			SELECT
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('type_name', 'NVARCHAR(MAX)') AS [type_name]
			FROM	@TARGET_XML.nodes('/DB_SCHEMA/TYPE_LIST/TYPE') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @TargetSchemaUserType


			-- COMPARE
			INSERT INTO @ComparisonSchemaUserType
			SELECT	ISNULL(SRC.schema_name, TGT.schema_name) AS schema_name,
					ISNULL(SRC.type_name, TGT.type_name) AS type_name,
					SRC.type_name AS source_type_name,
					TGT.type_name AS target_type_name
			FROM	@SourceSchemaUserType AS SRC
				FULL JOIN
					@TargetSchemaUserType AS TGT
				ON	SRC.schema_name = TGT.schema_name
					AND SRC.type_name = TGT.type_name
			WHERE SRC.type_name IS NULL OR TGT.type_name IS NULL


			-- RESULT
			IF EXISTS (SELECT TOP 1 1 FROM @ComparisonSchemaUserType)
				SELECT	ISNULL(
							@SOURCE_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)'), 
							@TARGET_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)')
						) AS 'Catalog Name', 
						*
				FROM	@ComparisonSchemaUserType
		END
		-- 7.PROCEDURE
		ELSE IF @ObjectType = (SELECT idx FROM @ObjectTypeList WHERE type = 'PROCEDURE')
		BEGIN
			-- SOURCE
			INSERT INTO @SourceSchemaProcedure
			SELECT
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('procedure_name', 'NVARCHAR(MAX)') AS [procedure_name],
					DATA.TAB.value('procedure_definition', 'NVARCHAR(MAX)') AS [procedure_definition]
			FROM	@SOURCE_XML.nodes('/DB_SCHEMA/PROCEDURE_LIST/PROCEDURE') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @SourceSchemaProcedure


			-- TARGET
			INSERT INTO @TargetSchemaProcedure
			SELECT
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('procedure_name', 'NVARCHAR(MAX)') AS [procedure_name],
					DATA.TAB.value('procedure_definition', 'NVARCHAR(MAX)') AS [procedure_definition]
			FROM	@TARGET_XML.nodes('/DB_SCHEMA/PROCEDURE_LIST/PROCEDURE') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @TargetSchemaProcedure


			-- COMPARE
			INSERT INTO @ComparisonSchemaProcedure 
			SELECT 
					ISNULL(SRC.schema_name, TGT.schema_name) AS [schema_name],
					ISNULL(SRC.procedure_name, TGT.procedure_name) AS [procedure_name],
					SRC.procedure_definition AS SOURCE_DEFINITION,
					TGT.procedure_definition AS TARGET_DEFINITION 
			FROM	@SourceSchemaProcedure AS SRC 
				FULL JOIN
					@TargetSchemaProcedure AS TGT 
				ON	SRC.schema_name = TGT.schema_name
				AND	SRC.procedure_name = TGT.procedure_name
			WHERE (SRC.procedure_name IS NULL OR TGT.procedure_name IS NULL)
				OR (dbo.ufnModifySourceString(SRC.procedure_definition) <> 
					dbo.ufnModifySourceString(TGT.procedure_definition)) 


			-- RESULT
			IF EXISTS (SELECT TOP 1 1 FROM @ComparisonSchemaProcedure)
				SELECT	ISNULL(
							@SOURCE_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)'), 
							@TARGET_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)')
						) AS 'Catalog Name', 
						*
				FROM	@ComparisonSchemaProcedure
		END
		-- 8.FUNCTION
		ELSE IF @ObjectType = (SELECT idx FROM @ObjectTypeList WHERE type = 'FUNCTION')
		BEGIN
			-- SOURCE
			INSERT INTO @SourceSchemaFunction
			SELECT
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('function_name', 'NVARCHAR(MAX)') AS [function_name],
					DATA.TAB.value('function_definition', 'NVARCHAR(MAX)') AS [function_definition]
			FROM	@SOURCE_XML.nodes('/DB_SCHEMA/FUNCTION_LIST/FUNCTION') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @SourceSchemaFunction


			-- TARGET
			INSERT INTO @TargetSchemaFunction
			SELECT
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('function_name', 'NVARCHAR(MAX)') AS [function_name],
					DATA.TAB.value('function_definition', 'NVARCHAR(MAX)') AS [function_definition]
			FROM	@TARGET_XML.nodes('/DB_SCHEMA/FUNCTION_LIST/FUNCTION') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @TargetSchemaFunction


			-- COMPARE
			INSERT INTO @ComparisonSchemaFunction
			SELECT 
					ISNULL(SRC.schema_name, TGT.schema_name) AS [schema_name],
					ISNULL(SRC.function_name, TGT.function_name) AS [function_name],
					SRC.function_definition AS [source_function_definition],
					TGT.function_definition AS [target_function_definition] 
			FROM	@SourceSchemaFunction AS SRC 
				FULL JOIN
					@TargetSchemaFunction AS TGT 
				ON	SRC.schema_name = TGT.schema_name
				AND	SRC.function_name = TGT.function_name
			WHERE (SRC.function_name IS NULL OR TGT.function_name IS NULL)
				OR (dbo.ufnModifySourceString(SRC.function_definition) <> 
					dbo.ufnModifySourceString(TGT.function_definition))


			-- RESULT
			IF EXISTS (SELECT TOP 1 1 FROM @ComparisonSchemaFunction)
				SELECT	ISNULL(
							@SOURCE_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)'), 
							@TARGET_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)')
						) AS 'Catalog Name', 
						*
				FROM	@ComparisonSchemaFunction
		END
		-- 10.TRIGGER
		ELSE IF @ObjectType = (SELECT idx FROM @ObjectTypeList WHERE type = 'TRIGGER')
		BEGIN
			-- SOURCE
			INSERT INTO @SourceSchemaTrigger
			SELECT
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('trigger_name', 'NVARCHAR(MAX)') AS [trigger_name],
					DATA.TAB.value('trigger_definition', 'NVARCHAR(MAX)') AS [trigger_definition]
			FROM	@SOURCE_XML.nodes('/DB_SCHEMA/TRIGGER_LIST/TRIGGER') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @SourceSchemaTrigger


			-- TARGET
			INSERT INTO @TargetSchemaTrigger
			SELECT
					DATA.TAB.value('object_id', 'INT') AS [object_id],
					DATA.TAB.value('schema_name', 'NVARCHAR(MAX)') AS [schema_name],
					DATA.TAB.value('trigger_name', 'NVARCHAR(MAX)') AS [trigger_name],
					DATA.TAB.value('trigger_definition', 'NVARCHAR(MAX)') AS [trigger_definition]
			FROM	@TARGET_XML.nodes('/DB_SCHEMA/TRIGGER_LIST/TRIGGER') DATA(TAB)
			
			IF (@DEBUG = 1) SELECT * FROM @TargetSchemaTrigger


			-- COMPARE
			INSERT INTO @ComparisonSchemaTrigger
			SELECT 
					ISNULL(SRC.schema_name, TGT.schema_name) AS [schema_name],
					ISNULL(SRC.trigger_name, TGT.trigger_name) AS [trigger_name],
					SRC.trigger_definition AS [source_trigger_definition],
					TGT.trigger_definition AS [target_trigger_definition] 
			FROM	@SourceSchemaTrigger AS SRC 
				FULL JOIN
					@TargetSchemaTrigger AS TGT 
				ON	SRC.schema_name = TGT.schema_name
				AND	SRC.trigger_name = TGT.trigger_name
			WHERE (SRC.trigger_name IS NULL OR TGT.trigger_name IS NULL)
				OR (dbo.ufnModifySourceString(SRC.trigger_definition) <> 
					dbo.ufnModifySourceString(TGT.trigger_definition))


			-- RESULT
			IF EXISTS (SELECT TOP 1 1 FROM @ComparisonSchemaTrigger)
				SELECT	ISNULL(
							@SOURCE_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)'), 
							@TARGET_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)')
						) AS 'Catalog Name', 
						*
				FROM	@ComparisonSchemaTrigger
		END
		-- 3.INDEX, 6.TYPE_COLUMN, 9.SEQUENCE, 11.SCHEMA ~ 17.DATABASE_TRIGGER
		ELSE IF EXISTS (SELECT 1 FROM @ObjectTypeList WHERE idx = @ObjectType)
		BEGIN
			DECLARE @TypeName	NVARCHAR(128) = (SELECT type FROM @ObjectTypeList WHERE idx = @ObjectType)
			-- 개체 이름 = 스키마.테이블(타입).이름 (없는 부분은 빠진다)
			DECLARE @ParentField	NVARCHAR(128) = IIF(@TypeName = 'TYPE_COLUMN', 'type_name', 'table_name')
			DECLARE @NameField	NVARCHAR(128) = CASE @TypeName
													WHEN 'INDEX'					THEN 'index_name'
													WHEN 'TYPE_COLUMN'				THEN 'column_name'
													WHEN 'SEQUENCE'					THEN 'sequence_name'
													WHEN 'ALIAS_TYPE'				THEN 'type_name'
													WHEN 'VIEW'						THEN 'view_name'
													WHEN 'FOREIGN_KEY'				THEN 'fk_name'
													WHEN 'CHECK_CONSTRAINT'			THEN 'constraint_name'
													WHEN 'XML_SCHEMA_COLLECTION'	THEN 'collection_name'
													WHEN 'DATABASE_TRIGGER'			THEN 'trigger_name'
												END
			-- 종류 이름을 변수로 찾기 위해 형식 없는 XML 로 바꾼다
			DECLARE @SourceUntyped	XML = CONVERT(XML, CONVERT(NVARCHAR(MAX), @SOURCE_XML))
			DECLARE @TargetUntyped	XML = CONVERT(XML, CONVERT(NVARCHAR(MAX), @TARGET_XML))

			-- SOURCE, TARGET
			INSERT INTO @SchemaField
			SELECT
					DOC.is_target,
					CONCAT_WS(N'.',
						DATA.TAB.value('(schema_name)[1]', 'NVARCHAR(128)'),
						DATA.TAB.value('(*[local-name(.) = sql:variable("@ParentField")])[1]', 'NVARCHAR(128)'),
						DATA.TAB.value('(*[local-name(.) = sql:variable("@NameField")])[1]', 'NVARCHAR(128)')),
					FLD.COL.value('local-name(.)', 'NVARCHAR(128)'),
					FLD.COL.value('.', 'NVARCHAR(MAX)')
			FROM	(VALUES (CONVERT(BIT, 0), @SourceUntyped), (CONVERT(BIT, 1), @TargetUntyped)) AS DOC(is_target, body)
				CROSS APPLY DOC.body.nodes('/DB_SCHEMA/*/*[local-name(.) = sql:variable("@TypeName")]') AS DATA(TAB)
				CROSS APPLY DATA.TAB.nodes('*') AS FLD(COL)

			IF (@DEBUG = 1) SELECT * FROM @SchemaField


			-- COMPARE: 한쪽에만 있는 개체
			INSERT INTO @ComparisonSchemaField
			SELECT	@TypeName, object_name, IIF(MIN(CONVERT(INT, is_target)) = 0, 'SOURCE_ONLY', 'TARGET_ONLY'), NULL, NULL, NULL
			FROM	@SchemaField
			GROUP BY object_name
			HAVING	MIN(CONVERT(INT, is_target)) = MAX(CONVERT(INT, is_target))

			-- COMPARE: 양쪽에 있고 속성이 다른 개체 (object_id, index_id 는 DB 마다 다르므로 뺀다)
			INSERT INTO @ComparisonSchemaField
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
			WHERE	ISNULL(SRC.field, TGT.field) NOT IN ('object_id', 'index_id')
				AND dbo.ufnModifySourceString(SRC.value) <> dbo.ufnModifySourceString(TGT.value)
				AND NOT EXISTS (SELECT 1 FROM @ComparisonSchemaField AS CMP WHERE CMP.object_name = ISNULL(SRC.object_name, TGT.object_name))


			-- RESULT
			IF EXISTS (SELECT TOP 1 1 FROM @ComparisonSchemaField)
				SELECT	ISNULL(
							@SOURCE_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)'), 
							@TARGET_XML.value('(/*/@catalog)[1]', 'VARCHAR(MAX)')
						) AS 'Catalog Name', 
						*
				FROM	@ComparisonSchemaField
				ORDER BY object_name, field
		END

		RETURN 
			(SELECT COUNT(*) FROM @ComparisonSchemaTable) +
			(SELECT COUNT(*) FROM @ComparisonSchemaTableColumn) +
			(SELECT COUNT(*) FROM @ComparisonSchemaIndexColumn) +
			(SELECT COUNT(*) FROM @ComparisonSchemaUserType) +
			(SELECT COUNT(*) FROM @ComparisonSchemaProcedure) +
			(SELECT COUNT(*) FROM @ComparisonSchemaFunction) +
			(SELECT COUNT(*) FROM @ComparisonSchemaTrigger) +
			(SELECT COUNT(DISTINCT object_name) FROM @ComparisonSchemaField)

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