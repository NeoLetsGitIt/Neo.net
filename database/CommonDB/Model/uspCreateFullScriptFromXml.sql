/*
	DB 명세 XML(xsd_Schema) 로 DB 객체 생성 스크립트를 만들고, 대상 DB 를 지정하면 실제로 생성한다.

	@SCHEMA_XML			uspGetSchemaFromDB 또는 uspGetXmlFromFile 로 얻은 XML
	@TargetCatalogName	NULL 이면 스크립트만 만든다. 지정하면 그 DB 에 객체를 생성한다. (빈 DB 를 전제로 한다)
	@Script				생성 스크립트 전체 (GO 로 구분). 실행했다면 실제로 성공한 순서대로 나열된다.

	생성 순서 (phase)
		10 SCHEMA				11 SCHEMA 소유자		15 XML_SCHEMA_COLLECTION
		20 ALIAS_TYPE			30 TYPE (테이블 타입)
		40 SEQUENCE				45 FUNCTION				50 TABLE (컬럼, 기본값, 계산 컬럼, IDENTITY)
		55 VIEW					60 PK / UNIQUE / INDEX	70 FOREIGN_KEY			80 CHECK_CONSTRAINT
		85 PROCEDURE			90 TRIGGER				91 TRIGGER 비활성화
		95 DATABASE_TRIGGER		96 DATABASE_TRIGGER 비활성화

	DB 수준 DDL 트리거(95, 96)는 재시도 반복이 모두 끝난 뒤 한 번만 실행한다.
	먼저 만들면 이후의 CREATE 문마다 트리거가 실행되어 로그가 쌓이거나, 트리거 오류로 DDL 이 롤백되기 때문이다.

	실행할 때 객체 간 의존성(테이블을 참조하는 함수, 함수를 쓰는 계산 컬럼 등)으로 실패한 문장은
	다음 패스에서 다시 시도하고, 한 패스에서 아무것도 성공하지 못하면 멈춘다.

	반환값: 0 = 전부 성공, 그 외 = 실패한 문장 수 (지원하지 않아 건너뛴 문장은 포함하지 않음)
	        예외가 발생하면 @ERROR_SQL_EXCEPTION
*/
CREATE PROCEDURE [dbo].[uspCreateFullScriptFromXml]
	@SCHEMA_XML			XML(dbo.xsd_Schema),
	@TargetCatalogName	NVARCHAR(128)	= NULL,
	@Script				NVARCHAR(MAX)	= NULL	OUTPUT,
	@DEBUG				BIT				= 0
AS
BEGIN
	SET NOCOUNT ON;
	-- 실패한 문장을 건너뛰고 다시 시도해야 하므로 XACT_ABORT 는 끈다
	SET XACT_ABORT OFF;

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

	DECLARE @CRLF	NCHAR(2) = NCHAR(13) + NCHAR(10),
			@TAB	NCHAR(1) = NCHAR(9)

	-- STRING_AGG 의 구분자는 리터럴이나 변수만 쓸 수 있다
	DECLARE @ColumnSeparator	NVARCHAR(10) = N',' + @CRLF + @TAB,
			@BlockSeparator		NVARCHAR(10) = @CRLF + @CRLF

	-- 인덱싱된 뷰, 필터링된 인덱스, 계산 컬럼 인덱스에 필요한 SET 옵션
	DECLARE @IndexSetOptions NVARCHAR(400) =
		N'SET ANSI_NULLS, ANSI_PADDING, ANSI_WARNINGS, ARITHABORT, CONCAT_NULL_YIELDS_NULL, QUOTED_IDENTIFIER ON; SET NUMERIC_ROUNDABORT OFF;' + @CRLF

	DECLARE @Statement TABLE (
		seq				INT IDENTITY(1, 1) PRIMARY KEY,
		phase			INT				NOT NULL,
		object_type		NVARCHAR(30)	NOT NULL,
		object_name		NVARCHAR(600)	NOT NULL,
		statement		NVARCHAR(MAX)	NULL,		-- NULL 이면 지원하지 않는 객체
		status			NVARCHAR(10)	NOT NULL DEFAULT (N'PENDING'),
		exec_order		INT				NULL,
		message			NVARCHAR(4000)	NULL
	)

	DECLARE @TableColumn TABLE (
		schema_name		SYSNAME,
		table_name		SYSNAME,
		column_id		INT,
		definition		NVARCHAR(MAX)
	)

	DECLARE @TypeColumn TABLE (
		schema_name		SYSNAME,
		type_name		SYSNAME,
		column_id		INT,
		definition		NVARCHAR(MAX)
	)

	DECLARE @Index TABLE (
		schema_name				SYSNAME,
		table_name				SYSNAME,
		index_id				INT,
		index_name				SYSNAME,
		type					INT,
		is_unique				INT,
		is_primary_key			INT,
		is_unique_constraint	INT,
		has_filter				INT,
		filter_definition		NVARCHAR(MAX),
		using_index_name	SYSNAME			NULL,
		secondary_type_desc		NVARCHAR(60)	NULL
	)

	DECLARE @IndexColumn TABLE (
		schema_name			SYSNAME,
		table_name			SYSNAME,
		index_id			INT,
		column_name			SYSNAME,
		index_column_id		INT,
		key_ordinal			INT,
		is_descending_key	INT,
		is_included_column	INT
	)

	BEGIN TRY

		IF @SCHEMA_XML IS NULL
		BEGIN
			PRINT N'@SCHEMA_XML 이 비어 있습니다.'
			RETURN @ERROR_INVALID_PARAM
		END

		IF @TargetCatalogName IS NOT NULL AND DB_ID(@TargetCatalogName) IS NULL
		BEGIN
			PRINT N'대상 DB(' + @TargetCatalogName + N')가 없습니다.'
			RETURN @ERROR_INVALID_PARAM
		END

		--------------------------------------------------------------------------------
		-- 10. SCHEMA, 11. SCHEMA 소유자 (dbo 가 아닐 때만, 대상에 해당 사용자가 없으면 실패로 남는다)
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	10, N'SCHEMA', QUOTENAME(S.schema_name),
				N'CREATE SCHEMA ' + QUOTENAME(S.schema_name)
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/SCHEMA_LIST/SCHEMA') AS X(N)
				CROSS APPLY (SELECT X.N.value('(schema_name)[1]', 'SYSNAME') AS schema_name) AS S
		ORDER BY S.schema_name

		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	11, N'SCHEMA_OWNER', QUOTENAME(S.schema_name),
				N'ALTER AUTHORIZATION ON SCHEMA::' + QUOTENAME(S.schema_name) + N' TO ' + QUOTENAME(S.owner_name)
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/SCHEMA_LIST/SCHEMA') AS X(N)
				CROSS APPLY (
					SELECT	X.N.value('(schema_name)[1]', 'SYSNAME') AS schema_name,
							X.N.value('(owner_name)[1]', 'SYSNAME') AS owner_name
				) AS S
		WHERE	S.owner_name IS NOT NULL
			AND S.owner_name <> N'dbo'
		ORDER BY S.schema_name

		--------------------------------------------------------------------------------
		-- 15. XML_SCHEMA_COLLECTION
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	15, N'XML_SCHEMA_COLLECTION', C.full_name,
				N'CREATE XML SCHEMA COLLECTION ' + C.full_name + N' AS N''' + REPLACE(C.definition, N'''', N'''''') + N''''
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/XML_SCHEMA_COLLECTION_LIST/XML_SCHEMA_COLLECTION') AS X(N)
				CROSS APPLY (
					SELECT	QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(collection_name)[1]', 'SYSNAME')) AS full_name,
							X.N.value('(collection_definition)[1]', 'NVARCHAR(MAX)') AS definition
				) AS C
		ORDER BY C.full_name

		--------------------------------------------------------------------------------
		-- 20. ALIAS_TYPE
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	20, N'ALIAS_TYPE', A.full_name,
				N'CREATE TYPE ' + A.full_name + N' FROM '
				+ dbo.ufnFormatDataType(A.base_type, N'sys', 0, A.max_length, A.[precision], A.scale)
				+ IIF(A.is_nullable = 1, N' NULL', N' NOT NULL')
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/ALIAS_TYPE_LIST/ALIAS_TYPE') AS X(N)
				CROSS APPLY (
					SELECT	QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(type_name)[1]', 'SYSNAME')) AS full_name,
							X.N.value('(base_type)[1]', 'SYSNAME') AS base_type,
							X.N.value('(max_length)[1]', 'INT') AS max_length,
							X.N.value('(precision)[1]', 'INT') AS [precision],
							X.N.value('(scale)[1]', 'INT') AS scale,
							X.N.value('(is_nullable)[1]', 'INT') AS is_nullable
				) AS A
		ORDER BY A.full_name

		--------------------------------------------------------------------------------
		-- 30. TYPE (테이블 타입)
		--------------------------------------------------------------------------------
		INSERT INTO @TypeColumn (schema_name, type_name, column_id, definition)
		SELECT	C.schema_name, C.type_name, C.column_id,
				QUOTENAME(C.column_name) + N' ' +
				CASE
					WHEN C.computed_definition IS NOT NULL THEN N'AS ' + C.computed_definition
					ELSE
						dbo.ufnFormatDataType(
							ISNULL(C.user_type_name, C.data_type), C.user_type_schema_name, IIF(C.user_type_name IS NULL, 0, 1),
							C.data_length, C.[precision], C.scale)
						+ IIF(C.collation_name IS NOT NULL AND C.user_type_name IS NULL, N' COLLATE ' + C.collation_name, N'')
						+ IIF(C.is_identity = 1, N' IDENTITY(' + ISNULL(C.identity_seed, N'1') + N', ' + ISNULL(C.identity_increment, N'1') + N')', N'')
						+ IIF(C.is_nullable = 1, N' NULL', N' NOT NULL')
						+ ISNULL(N' DEFAULT ' + C.default_definition, N'')
				END
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/TYPE_COLUMN_LIST/TYPE_COLUMN') AS X(N)
				CROSS APPLY (
					SELECT	X.N.value('(schema_name)[1]', 'SYSNAME') AS schema_name,
							X.N.value('(type_name)[1]', 'SYSNAME') AS type_name,
							X.N.value('(column_id)[1]', 'INT') AS column_id,
							X.N.value('(column_name)[1]', 'SYSNAME') AS column_name,
							X.N.value('(data_type)[1]', 'SYSNAME') AS data_type,
							X.N.value('(data_length)[1]', 'INT') AS data_length,
							X.N.value('(is_nullable)[1]', 'INT') AS is_nullable,
							X.N.value('(precision)[1]', 'INT') AS [precision],
							X.N.value('(scale)[1]', 'INT') AS scale,
							X.N.value('(collation_name)[1]', 'SYSNAME') AS collation_name,
							X.N.value('(is_identity)[1]', 'INT') AS is_identity,
							X.N.value('(identity_seed)[1]', 'NVARCHAR(50)') AS identity_seed,
							X.N.value('(identity_increment)[1]', 'NVARCHAR(50)') AS identity_increment,
							X.N.value('(default_definition)[1]', 'NVARCHAR(MAX)') AS default_definition,
							X.N.value('(computed_definition)[1]', 'NVARCHAR(MAX)') AS computed_definition,
							X.N.value('(user_type_schema_name)[1]', 'SYSNAME') AS user_type_schema_name,
							X.N.value('(user_type_name)[1]', 'SYSNAME') AS user_type_name
				) AS C

		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	30, N'TYPE', T.full_name,
				N'CREATE TYPE ' + T.full_name + N' AS TABLE (' + @CRLF + @TAB
				+ (
					SELECT	STRING_AGG(TC.definition, @ColumnSeparator) WITHIN GROUP (ORDER BY TC.column_id)
					FROM	@TypeColumn AS TC
					WHERE	TC.schema_name = T.schema_name
						AND TC.type_name = T.type_name
				)
				+ ISNULL(N',' + @CRLF + @TAB + T.constraint_definition, N'')
				+ @CRLF + N')'
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/TYPE_LIST/TYPE') AS X(N)
				CROSS APPLY (
					SELECT	X.N.value('(schema_name)[1]', 'SYSNAME') AS schema_name,
							X.N.value('(type_name)[1]', 'SYSNAME') AS type_name,
							QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(type_name)[1]', 'SYSNAME')) AS full_name,
							X.N.value('(constraint_definition)[1]', 'NVARCHAR(MAX)') AS constraint_definition
				) AS T
		ORDER BY T.full_name

		--------------------------------------------------------------------------------
		-- 40. SEQUENCE
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	40, N'SEQUENCE', S.full_name,
				N'CREATE SEQUENCE ' + S.full_name + N' AS '
				+ dbo.ufnFormatDataType(S.data_type, S.type_schema_name, IIF(ISNULL(S.type_schema_name, N'sys') = N'sys', 0, 1), NULL, S.[precision], S.scale)
				+ @CRLF + @TAB + N'START WITH ' + S.start_value
				+ N' INCREMENT BY ' + S.increment
				+ N' MINVALUE ' + S.minimum_value
				+ N' MAXVALUE ' + S.maximum_value
				+ IIF(S.is_cycling = 1, N' CYCLE', N' NO CYCLE')
				+ CASE
					WHEN S.is_cached = 0 THEN N' NO CACHE'
					WHEN S.cache_size IS NOT NULL THEN N' CACHE ' + S.cache_size
					ELSE N' CACHE'
				  END
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/SEQUENCE_LIST/SEQUENCE') AS X(N)
				CROSS APPLY (
					SELECT	QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(sequence_name)[1]', 'SYSNAME')) AS full_name,
							X.N.value('(data_type)[1]', 'SYSNAME') AS data_type,
							X.N.value('(type_schema_name)[1]', 'SYSNAME') AS type_schema_name,
							X.N.value('(precision)[1]', 'INT') AS [precision],
							X.N.value('(scale)[1]', 'INT') AS scale,
							X.N.value('(start_value)[1]', 'NVARCHAR(50)') AS start_value,
							X.N.value('(increment)[1]', 'NVARCHAR(50)') AS increment,
							X.N.value('(minimum_value)[1]', 'NVARCHAR(50)') AS minimum_value,
							X.N.value('(maximum_value)[1]', 'NVARCHAR(50)') AS maximum_value,
							X.N.value('(cache_size)[1]', 'NVARCHAR(50)') AS cache_size,
							X.N.value('(is_cycling)[1]', 'INT') AS is_cycling,
							X.N.value('(is_cached)[1]', 'INT') AS is_cached
				) AS S
		ORDER BY S.full_name

		--------------------------------------------------------------------------------
		-- 45. FUNCTION (원문 CREATE 문 그대로)
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	45, N'FUNCTION',
				QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(function_name)[1]', 'SYSNAME')),
				X.N.value('(function_definition)[1]', 'NVARCHAR(MAX)')
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/FUNCTION_LIST/FUNCTION') AS X(N)

		--------------------------------------------------------------------------------
		-- 50. TABLE
		--------------------------------------------------------------------------------
		INSERT INTO @TableColumn (schema_name, table_name, column_id, definition)
		SELECT	C.schema_name, C.table_name, C.column_id,
				QUOTENAME(C.col_name) + N' ' +
				CASE
					WHEN C.is_computed = 1 AND C.computed_definition IS NOT NULL THEN
						N'AS ' + C.computed_definition
						+ IIF(C.is_persisted = 1, N' PERSISTED' + IIF(C.is_nullable = 0, N' NOT NULL', N''), N'')
					ELSE
						IIF(C.xml_collection_name IS NOT NULL,
							N'[xml](' + IIF(C.xml_is_document = 1, N'DOCUMENT ', N'CONTENT ')
								+ QUOTENAME(C.xml_collection_schema_name) + N'.' + QUOTENAME(C.xml_collection_name) + N')',
							dbo.ufnFormatDataType(C.col_type, C.type_schema_name, ISNULL(C.is_user_defined_type, 0), C.max_length, C.[precision], C.scale))
						+ IIF(C.collation_name IS NOT NULL AND ISNULL(C.is_user_defined_type, 0) = 0, N' COLLATE ' + C.collation_name, N'')
						+ IIF(C.is_identity = 1, N' IDENTITY(' + ISNULL(C.identity_seed, N'1') + N', ' + ISNULL(C.identity_increment, N'1') + N')', N'')
						+ IIF(C.is_rowguidcol = 1, N' ROWGUIDCOL', N'')
						+ IIF(C.is_nullable = 1, N' NULL', N' NOT NULL')
						+ IIF(C.default_definition IS NOT NULL,
							IIF(ISNULL(C.dft_name, N'') <> N'', N' CONSTRAINT ' + QUOTENAME(C.dft_name), N'') + N' DEFAULT ' + C.default_definition,
							N'')
				END
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/TABLE_COLUMN_LIST/TABLE_COLUMN') AS X(N)
				CROSS APPLY (
					SELECT	X.N.value('(schema_name)[1]', 'SYSNAME') AS schema_name,
							X.N.value('(table_name)[1]', 'SYSNAME') AS table_name,
							X.N.value('(column_id)[1]', 'INT') AS column_id,
							X.N.value('(col_name)[1]', 'SYSNAME') AS col_name,
							X.N.value('(col_type)[1]', 'SYSNAME') AS col_type,
							X.N.value('(max_length)[1]', 'INT') AS max_length,
							X.N.value('(is_nullable)[1]', 'INT') AS is_nullable,
							X.N.value('(is_identity)[1]', 'INT') AS is_identity,
							X.N.value('(dft_name)[1]', 'SYSNAME') AS dft_name,
							X.N.value('(type_schema_name)[1]', 'SYSNAME') AS type_schema_name,
							X.N.value('(is_user_defined_type)[1]', 'INT') AS is_user_defined_type,
							X.N.value('(precision)[1]', 'INT') AS [precision],
							X.N.value('(scale)[1]', 'INT') AS scale,
							X.N.value('(collation_name)[1]', 'SYSNAME') AS collation_name,
							X.N.value('(is_computed)[1]', 'INT') AS is_computed,
							X.N.value('(computed_definition)[1]', 'NVARCHAR(MAX)') AS computed_definition,
							X.N.value('(is_persisted)[1]', 'INT') AS is_persisted,
							X.N.value('(default_definition)[1]', 'NVARCHAR(MAX)') AS default_definition,
							X.N.value('(identity_seed)[1]', 'NVARCHAR(50)') AS identity_seed,
							X.N.value('(identity_increment)[1]', 'NVARCHAR(50)') AS identity_increment,
							X.N.value('(is_rowguidcol)[1]', 'INT') AS is_rowguidcol,
							X.N.value('(xml_collection_schema_name)[1]', 'SYSNAME') AS xml_collection_schema_name,
							X.N.value('(xml_collection_name)[1]', 'SYSNAME') AS xml_collection_name,
							X.N.value('(xml_is_document)[1]', 'INT') AS xml_is_document
				) AS C

		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	50, N'TABLE', QUOTENAME(TC.schema_name) + N'.' + QUOTENAME(TC.table_name),
				N'CREATE TABLE ' + QUOTENAME(TC.schema_name) + N'.' + QUOTENAME(TC.table_name) + N' (' + @CRLF + @TAB
				+ STRING_AGG(TC.definition, @ColumnSeparator) WITHIN GROUP (ORDER BY TC.column_id)
				+ @CRLF + N')'
		FROM	@TableColumn AS TC
		GROUP BY TC.schema_name, TC.table_name
		ORDER BY TC.schema_name, TC.table_name

		--------------------------------------------------------------------------------
		-- 55. VIEW (원문 CREATE 문 그대로)
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	55, N'VIEW',
				QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(view_name)[1]', 'SYSNAME')),
				X.N.value('(view_definition)[1]', 'NVARCHAR(MAX)')
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/VIEW_LIST/VIEW') AS X(N)

		--------------------------------------------------------------------------------
		-- 60. PRIMARY KEY / UNIQUE 제약 / INDEX
		--------------------------------------------------------------------------------
		INSERT INTO @Index
		SELECT	X.N.value('(schema_name)[1]', 'SYSNAME'),
				X.N.value('(table_name)[1]', 'SYSNAME'),
				X.N.value('(index_id)[1]', 'INT'),
				X.N.value('(index_name)[1]', 'SYSNAME'),
				X.N.value('(type)[1]', 'INT'),
				X.N.value('(is_unique)[1]', 'INT'),
				X.N.value('(is_primary_key)[1]', 'INT'),
				ISNULL(X.N.value('(is_unique_constraint)[1]', 'INT'), 0),
				X.N.value('(has_filter)[1]', 'INT'),
				X.N.value('(filter_definition)[1]', 'NVARCHAR(MAX)'),
				X.N.value('(using_index_name)[1]', 'SYSNAME'),
				X.N.value('(secondary_type_desc)[1]', 'NVARCHAR(60)')
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/INDEX_LIST/INDEX') AS X(N)

		INSERT INTO @IndexColumn
		SELECT	X.N.value('(schema_name)[1]', 'SYSNAME'),
				X.N.value('(table_name)[1]', 'SYSNAME'),
				X.N.value('(index_id)[1]', 'INT'),
				X.N.value('(column_name)[1]', 'SYSNAME'),
				X.N.value('(index_column_id)[1]', 'INT'),
				X.N.value('(key_ordinal)[1]', 'INT'),
				X.N.value('(is_descending_key)[1]', 'INT'),
				X.N.value('(is_included_column)[1]', 'INT')
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/INDEX_COLUMN_LIST/INDEX_COLUMN') AS X(N)

		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	60,
				CASE
					WHEN I.is_primary_key = 1 THEN N'PRIMARY_KEY'
					WHEN I.is_unique_constraint = 1 THEN N'UNIQUE_CONSTRAINT'
					ELSE N'INDEX'
				END,
				K.table_full_name + N'.' + QUOTENAME(I.index_name),
				CASE
					WHEN I.is_primary_key = 1 THEN
						N'ALTER TABLE ' + K.table_full_name + N' ADD CONSTRAINT ' + QUOTENAME(I.index_name)
						+ N' PRIMARY KEY ' + K.clustering + N' (' + K.key_list + N')'
					WHEN I.is_unique_constraint = 1 THEN
						N'ALTER TABLE ' + K.table_full_name + N' ADD CONSTRAINT ' + QUOTENAME(I.index_name)
						+ N' UNIQUE ' + K.clustering + N' (' + K.key_list + N')'
					WHEN I.type IN (1, 2) THEN
						@IndexSetOptions
						+ N'CREATE ' + IIF(I.is_unique = 1, N'UNIQUE ', N'') + K.clustering + N' INDEX ' + QUOTENAME(I.index_name)
						+ N' ON ' + K.table_full_name + N' (' + K.key_list + N')'
						+ ISNULL(@CRLF + @TAB + N'INCLUDE (' + K.include_list + N')', N'')
						+ IIF(I.has_filter = 1, @CRLF + @TAB + N'WHERE ' + I.filter_definition, N'')
					WHEN I.type = 5 THEN
						@IndexSetOptions
						+ N'CREATE CLUSTERED COLUMNSTORE INDEX ' + QUOTENAME(I.index_name) + N' ON ' + K.table_full_name
					WHEN I.type = 6 THEN
						@IndexSetOptions
						+ N'CREATE NONCLUSTERED COLUMNSTORE INDEX ' + QUOTENAME(I.index_name)
						+ N' ON ' + K.table_full_name + N' (' + K.all_column_list + N')'
						+ IIF(I.has_filter = 1, @CRLF + @TAB + N'WHERE ' + I.filter_definition, N'')
					WHEN I.type = 3 AND I.using_index_name IS NULL THEN
						@IndexSetOptions
						+ N'CREATE PRIMARY XML INDEX ' + QUOTENAME(I.index_name)
						+ N' ON ' + K.table_full_name + N' (' + K.all_column_list + N')'
					WHEN I.type = 3 THEN
						@IndexSetOptions
						+ N'CREATE XML INDEX ' + QUOTENAME(I.index_name)
						+ N' ON ' + K.table_full_name + N' (' + K.all_column_list + N')'
						+ N' USING XML INDEX ' + QUOTENAME(I.using_index_name) + N' FOR ' + I.secondary_type_desc
					ELSE NULL	-- 공간, 해시 인덱스 등은 지원하지 않음
				END
		FROM	@Index AS I
				CROSS APPLY (
					SELECT	QUOTENAME(I.schema_name) + N'.' + QUOTENAME(I.table_name) AS table_full_name,
							IIF(I.type = 1, N'CLUSTERED', N'NONCLUSTERED') AS clustering,
							(
								SELECT	STRING_AGG(QUOTENAME(IC.column_name) + IIF(IC.is_descending_key = 1, N' DESC', N' ASC'), N', ')
										WITHIN GROUP (ORDER BY IC.key_ordinal)
								FROM	@IndexColumn AS IC
								WHERE	IC.schema_name = I.schema_name AND IC.table_name = I.table_name AND IC.index_id = I.index_id
									AND IC.key_ordinal > 0
							) AS key_list,
							(
								SELECT	STRING_AGG(QUOTENAME(IC.column_name), N', ') WITHIN GROUP (ORDER BY IC.index_column_id)
								FROM	@IndexColumn AS IC
								WHERE	IC.schema_name = I.schema_name AND IC.table_name = I.table_name AND IC.index_id = I.index_id
									AND IC.is_included_column = 1
							) AS include_list,
							(
								SELECT	STRING_AGG(QUOTENAME(IC.column_name), N', ') WITHIN GROUP (ORDER BY IC.index_column_id)
								FROM	@IndexColumn AS IC
								WHERE	IC.schema_name = I.schema_name AND IC.table_name = I.table_name AND IC.index_id = I.index_id
							) AS all_column_list
				) AS K
		ORDER BY I.is_primary_key DESC, I.type, I.schema_name, I.table_name, I.index_id

		--------------------------------------------------------------------------------
		-- 70. FOREIGN_KEY
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	70, N'FOREIGN_KEY', F.table_full_name + N'.' + QUOTENAME(F.fk_name),
				N'ALTER TABLE ' + F.table_full_name + N' WITH ' + IIF(F.is_not_trusted = 1, N'NOCHECK', N'CHECK')
				+ N' ADD CONSTRAINT ' + QUOTENAME(F.fk_name) + N' FOREIGN KEY (' + F.column_list + N')' + @CRLF + @TAB
				+ N'REFERENCES ' + QUOTENAME(F.ref_schema_name) + N'.' + QUOTENAME(F.ref_table_name) + N' (' + F.ref_column_list + N')'
				+ IIF(F.delete_action <> N'NO ACTION', N' ON DELETE ' + F.delete_action, N'')
				+ IIF(F.update_action <> N'NO ACTION', N' ON UPDATE ' + F.update_action, N'')
				+ IIF(F.is_not_for_replication = 1, N' NOT FOR REPLICATION', N'')
				+ IIF(F.is_disabled = 1, N';' + @CRLF + N'ALTER TABLE ' + F.table_full_name + N' NOCHECK CONSTRAINT ' + QUOTENAME(F.fk_name), N'')
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/FOREIGN_KEY_LIST/FOREIGN_KEY') AS X(N)
				CROSS APPLY (
					SELECT	QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(table_name)[1]', 'SYSNAME')) AS table_full_name,
							X.N.value('(fk_name)[1]', 'SYSNAME') AS fk_name,
							X.N.value('(column_list)[1]', 'NVARCHAR(MAX)') AS column_list,
							X.N.value('(ref_schema_name)[1]', 'SYSNAME') AS ref_schema_name,
							X.N.value('(ref_table_name)[1]', 'SYSNAME') AS ref_table_name,
							X.N.value('(ref_column_list)[1]', 'NVARCHAR(MAX)') AS ref_column_list,
							X.N.value('(delete_action)[1]', 'NVARCHAR(30)') AS delete_action,
							X.N.value('(update_action)[1]', 'NVARCHAR(30)') AS update_action,
							X.N.value('(is_disabled)[1]', 'INT') AS is_disabled,
							X.N.value('(is_not_trusted)[1]', 'INT') AS is_not_trusted,
							X.N.value('(is_not_for_replication)[1]', 'INT') AS is_not_for_replication
				) AS F
		ORDER BY F.table_full_name, F.fk_name

		--------------------------------------------------------------------------------
		-- 80. CHECK_CONSTRAINT
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	80, N'CHECK_CONSTRAINT', C.table_full_name + N'.' + QUOTENAME(C.constraint_name),
				N'ALTER TABLE ' + C.table_full_name + N' WITH ' + IIF(C.is_not_trusted = 1, N'NOCHECK', N'CHECK')
				+ N' ADD CONSTRAINT ' + QUOTENAME(C.constraint_name) + N' CHECK '
				+ IIF(C.is_not_for_replication = 1, N'NOT FOR REPLICATION ', N'') + C.check_definition
				+ IIF(C.is_disabled = 1, N';' + @CRLF + N'ALTER TABLE ' + C.table_full_name + N' NOCHECK CONSTRAINT ' + QUOTENAME(C.constraint_name), N'')
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/CHECK_CONSTRAINT_LIST/CHECK_CONSTRAINT') AS X(N)
				CROSS APPLY (
					SELECT	QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(table_name)[1]', 'SYSNAME')) AS table_full_name,
							X.N.value('(constraint_name)[1]', 'SYSNAME') AS constraint_name,
							X.N.value('(check_definition)[1]', 'NVARCHAR(MAX)') AS check_definition,
							X.N.value('(is_disabled)[1]', 'INT') AS is_disabled,
							X.N.value('(is_not_trusted)[1]', 'INT') AS is_not_trusted,
							X.N.value('(is_not_for_replication)[1]', 'INT') AS is_not_for_replication
				) AS C
		ORDER BY C.table_full_name, C.constraint_name

		--------------------------------------------------------------------------------
		-- 85. PROCEDURE (원문 CREATE 문 그대로)
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	85, N'PROCEDURE',
				QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(procedure_name)[1]', 'SYSNAME')),
				X.N.value('(procedure_definition)[1]', 'NVARCHAR(MAX)')
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/PROCEDURE_LIST/PROCEDURE') AS X(N)

		--------------------------------------------------------------------------------
		-- 90. TRIGGER (원문 CREATE 문 그대로), 91. 비활성 트리거
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	90, N'TRIGGER',
				QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(trigger_name)[1]', 'SYSNAME')),
				X.N.value('(trigger_definition)[1]', 'NVARCHAR(MAX)')
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/TRIGGER_LIST/TRIGGER') AS X(N)

		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	91, N'TRIGGER_DISABLE', T.trigger_full_name,
				N'DISABLE TRIGGER ' + T.trigger_full_name + N' ON ' + T.parent_full_name
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/TRIGGER_LIST/TRIGGER') AS X(N)
				CROSS APPLY (
					SELECT	QUOTENAME(X.N.value('(schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(trigger_name)[1]', 'SYSNAME')) AS trigger_full_name,
							QUOTENAME(X.N.value('(parent_schema_name)[1]', 'SYSNAME')) + N'.' + QUOTENAME(X.N.value('(parent_name)[1]', 'SYSNAME')) AS parent_full_name,
							X.N.value('(is_disabled)[1]', 'INT') AS is_disabled
				) AS T
		WHERE	T.is_disabled = 1
			AND T.parent_full_name IS NOT NULL

		--------------------------------------------------------------------------------
		-- 95. DATABASE_TRIGGER (원문 CREATE 문 그대로), 96. 비활성 DB 트리거
		--------------------------------------------------------------------------------
		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	95, N'DATABASE_TRIGGER', QUOTENAME(T.trigger_name), T.definition
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/DATABASE_TRIGGER_LIST/DATABASE_TRIGGER') AS X(N)
				CROSS APPLY (
					SELECT	X.N.value('(trigger_name)[1]', 'SYSNAME') AS trigger_name,
							X.N.value('(trigger_definition)[1]', 'NVARCHAR(MAX)') AS definition
				) AS T
		ORDER BY T.trigger_name

		INSERT INTO @Statement (phase, object_type, object_name, statement)
		SELECT	96, N'DATABASE_TRIGGER_DISABLE', QUOTENAME(T.trigger_name),
				N'DISABLE TRIGGER ' + QUOTENAME(T.trigger_name) + N' ON DATABASE'
		FROM	@SCHEMA_XML.nodes('/DB_SCHEMA/DATABASE_TRIGGER_LIST/DATABASE_TRIGGER') AS X(N)
				CROSS APPLY (
					SELECT	X.N.value('(trigger_name)[1]', 'SYSNAME') AS trigger_name,
							X.N.value('(is_disabled)[1]', 'INT') AS is_disabled
				) AS T
		WHERE	T.is_disabled = 1
		ORDER BY T.trigger_name

		-- 지원하지 않는 객체
		UPDATE	@Statement
		SET		status = N'SKIPPED',
				message = N'지원하지 않는 객체 형식입니다.'
		WHERE	statement IS NULL

		--------------------------------------------------------------------------------
		-- 실행 (대상 DB 를 지정한 경우)
		--------------------------------------------------------------------------------
		IF @TargetCatalogName IS NOT NULL
		BEGIN
			DECLARE @ExecProc	NVARCHAR(400)	= QUOTENAME(@TargetCatalogName) + N'.sys.sp_executesql',
					@Pass		INT				= 0,
					@Progress	INT				= 1,
					@ExecOrder	INT				= 0,
					@CurSeq		INT,
					@CurSql		NVARCHAR(MAX),
					@DeferredPhase	INT			= 95	-- 이 단계부터는 재시도 반복이 끝난 뒤 실행

			WHILE @Progress > 0 AND EXISTS (SELECT 1 FROM @Statement WHERE status = N'PENDING' AND phase < @DeferredPhase)
			BEGIN
				SELECT	@Pass = @Pass + 1,
						@Progress = 0,
						@CurSeq = 0

				WHILE 1 = 1
				BEGIN
					SELECT	TOP (1)
							@CurSeq = seq,
							@CurSql = statement
					FROM	@Statement
					WHERE	status = N'PENDING'
						AND phase < @DeferredPhase
						AND seq > @CurSeq
					ORDER BY seq

					IF @@ROWCOUNT = 0 BREAK

					BEGIN TRY
						EXEC @ExecProc @stmt = @CurSql

						SELECT	@ExecOrder = @ExecOrder + 1,
								@Progress = @Progress + 1

						UPDATE	@Statement
						SET		status = N'OK',
								exec_order = @ExecOrder,
								message = NULL
						WHERE	seq = @CurSeq
					END TRY
					BEGIN CATCH
						UPDATE	@Statement
						SET		message = LEFT(N'[pass ' + CAST(@Pass AS NVARCHAR(10)) + N'] ' + ERROR_MESSAGE(), 4000)
						WHERE	seq = @CurSeq
					END CATCH
				END

				IF @DEBUG = 1
					PRINT N'pass ' + CAST(@Pass AS NVARCHAR(10)) + N': ' + CAST(@Progress AS NVARCHAR(10)) + N' succeeded'
			END

			-- DB 수준 DDL 트리거: 다른 객체를 모두 만든 뒤 순서대로 한 번만 실행한다 (재시도 없음)
			SET @CurSeq = 0

			WHILE 1 = 1
			BEGIN
				SELECT	TOP (1)
						@CurSeq = seq,
						@CurSql = statement
				FROM	@Statement
				WHERE	status = N'PENDING'
					AND phase >= @DeferredPhase
					AND seq > @CurSeq
				ORDER BY seq

				IF @@ROWCOUNT = 0 BREAK

				BEGIN TRY
					EXEC @ExecProc @stmt = @CurSql

					SET @ExecOrder = @ExecOrder + 1

					UPDATE	@Statement
					SET		status = N'OK',
							exec_order = @ExecOrder,
							message = NULL
					WHERE	seq = @CurSeq
				END TRY
				BEGIN CATCH
					UPDATE	@Statement
					SET		message = LEFT(N'[final] ' + ERROR_MESSAGE(), 4000)
					WHERE	seq = @CurSeq
				END CATCH
			END

			UPDATE	@Statement
			SET		status = N'FAILED'
			WHERE	status = N'PENDING'
		END
		ELSE
		BEGIN
			UPDATE	@Statement
			SET		status = N'SCRIPTED'
			WHERE	status = N'PENDING'
		END

		--------------------------------------------------------------------------------
		-- 스크립트 (실행했다면 성공한 순서, 실패한 문장은 맨 뒤)
		--------------------------------------------------------------------------------
		SELECT	@Script =
					N'SET ANSI_NULLS ON' + @CRLF + N'GO' + @CRLF + N'SET QUOTED_IDENTIFIER ON' + @CRLF + N'GO' + @CRLF + @CRLF
					+ STRING_AGG(
						CAST(N'-- ' + object_type + N' ' + object_name + IIF(status = N'FAILED', N' (FAILED)', N'') AS NVARCHAR(MAX))
						+ @CRLF + statement + @CRLF + N'GO',
						@BlockSeparator
					  ) WITHIN GROUP (ORDER BY ISNULL(exec_order, 2147483647), seq)
		FROM	@Statement
		WHERE	statement IS NOT NULL

		--------------------------------------------------------------------------------
		-- 결과
		--------------------------------------------------------------------------------
		SELECT	object_type,
				COUNT(*) AS total,
				SUM(IIF(status IN (N'OK', N'SCRIPTED'), 1, 0)) AS succeeded,
				SUM(IIF(status = N'FAILED', 1, 0)) AS failed,
				SUM(IIF(status = N'SKIPPED', 1, 0)) AS skipped
		FROM	@Statement
		GROUP BY object_type
		ORDER BY MIN(phase)

		SELECT	seq, phase, object_type, object_name, status, exec_order, message, statement
		FROM	@Statement
		WHERE	@DEBUG = 1
			OR status IN (N'FAILED', N'SKIPPED')
		ORDER BY seq

		RETURN (SELECT COUNT(*) FROM @Statement WHERE status = N'FAILED');

	END TRY
	BEGIN CATCH
		DECLARE
			@ERROR_NUMBER		INT				= ERROR_NUMBER(),
			@ERROR_SEVERITY		INT				= ERROR_SEVERITY(),
			@ERROR_STATE		INT				= ERROR_STATE(),
			@ERROR_PROCEDURE	NVARCHAR(126)	= ERROR_PROCEDURE(),
			@ERROR_LINE			INT				= ERROR_LINE(),
			@ERROR_MESSAGE		NVARCHAR(2048)	= ERROR_MESSAGE(),
			@CALLER				NVARCHAR(128)	= OBJECT_NAME(@@PROCID);

		EXEC dbo.uspLogErrorHandle
			@ERROR_NUMBER,
			@ERROR_SEVERITY,
			@ERROR_STATE,
			@ERROR_PROCEDURE,
			@ERROR_LINE,
			@ERROR_MESSAGE,
			@CALLER

		RETURN @ERROR_SQL_EXCEPTION
	END CATCH
END
GO

/* TEST CODE
-- 1) 스크립트만 만들기
DECLARE @Xml XML(dbo.xsd_Schema), @Script NVARCHAR(MAX)
EXEC dbo.uspGetSchemaFromDB N'AdventureWorks2017', @Xml OUTPUT
EXEC dbo.uspCreateFullScriptFromXml @Xml, NULL, @Script OUTPUT
SELECT @Script

-- 2) 빈 DB 에 생성하기
DECLARE @Xml XML(dbo.xsd_Schema), @Script NVARCHAR(MAX), @Failed INT
EXEC dbo.uspGetXmlFromFile N'AdventureWorks2017.xml', N'D:\Schema', @Xml OUTPUT
EXEC @Failed = dbo.uspCreateFullScriptFromXml @Xml, N'NewEmptyDB', @Script OUTPUT
SELECT @Failed AS failed_count
*/
