CREATE PROCEDURE [dbo].[uspGetSchemaObjectByType]
	@CatalogName		NVARCHAR(MAX),
	@ObjectType			TINYINT,
	@OutputAsXML		BIT = 1,
	@OutputXML			XML	= NULL	OUTPUT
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

	/*
		@ObjectType 번호 (xsd_Schema 의 DB_SCHEMA 하위 순서와 같다)
			 1 TABLE			 2 TABLE_COLUMN		 3 INDEX			 4 INDEX_COLUMN		 5 TYPE (테이블 타입)
			 6 TYPE_COLUMN		 7 PROCEDURE		 8 FUNCTION			 9 SEQUENCE			10 TRIGGER
			11 SCHEMA			12 ALIAS_TYPE		13 VIEW				14 FOREIGN_KEY		15 CHECK_CONSTRAINT
			16 XML_SCHEMA_COLLECTION	17 DATABASE_TRIGGER

		쿼리는 대상 카탈로그의 sp_executesql([CATALOG].sys.sp_executesql)로 실행한다.
		XML_SCHEMA_NAMESPACE() 처럼 현재 DB 기준으로 동작하는 함수가 있기 때문이다.
		카탈로그 뷰는 계속 [CATALOG].sys.* 3부분 이름으로 참조한다.
	*/

	DECLARE @SQL_BY_OBJECT_TYPE TABLE (
		object_type INT IDENTITY(1, 1),
		query NVARCHAR(MAX)
	)

	DECLARE @ClauseAsXML NVARCHAR(MAX) = 'FOR XML RAW(''[OBJECT_TYPE]''),
		ROOT(''[OBJECT_TYPE]_LIST''), ELEMENTS'

	-- 1. TABLE (PK 가 없는 테이블도 포함, 이때 pk_name 은 빈 문자열)
	DECLARE @SQL_TABLE NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				TAB.object_id AS [object_id],
				SCM.name AS [schema_name],
				TAB.name AS [table_name],
				ISNULL(PK.name, '''') AS [pk_name]
		FROM [CATALOG].sys.tables AS TAB
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON TAB.schema_id = SCM.schema_id
			LEFT OUTER JOIN [CATALOG].sys.key_constraints AS PK
				ON TAB.object_id = PK.parent_object_id
				AND PK.type = ''PK''
		WHERE TAB.is_ms_shipped = 0
			AND TAB.name NOT IN (''__RefactorLog'')
		ORDER BY SCM.name, TAB.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'TABLE'), '')

	-- 2. TABLE_COLUMN
	DECLARE @SQL_TABLE_COLUMN NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				TAB.object_id AS [object_id],
				SCM.name AS [schema_name],
				TAB.name AS [table_name],
				COL.column_id,
				COL.name AS [col_name],
				TYP.name AS [col_type],
				COL.max_length,
				COL.is_nullable,
				COL.is_identity,
				ISNULL(DFT.name, '''') AS [dft_name],
				TSC.name AS [type_schema_name],
				UTY.is_user_defined AS [is_user_defined_type],
				COL.[precision] AS [precision],
				COL.[scale] AS [scale],
				COL.collation_name AS [collation_name],
				COL.is_computed AS [is_computed],
				CMP.definition AS [computed_definition],
				CMP.is_persisted AS [is_persisted],
				DFC.definition AS [default_definition],
				CAST(IDC.seed_value AS NVARCHAR(50)) AS [identity_seed],
				CAST(IDC.increment_value AS NVARCHAR(50)) AS [identity_increment],
				COL.is_rowguidcol AS [is_rowguidcol],
				XSS.name AS [xml_collection_schema_name],
				XSC.name AS [xml_collection_name],
				IIF(XSC.name IS NULL, NULL, COL.is_xml_document) AS [xml_is_document]
		FROM [CATALOG].sys.all_objects AS TAB
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON TAB.schema_id = SCM.schema_id
			INNER JOIN [CATALOG].sys.all_columns AS COL
				ON TAB.object_id = COL.object_id
			INNER JOIN [CATALOG].sys.systypes AS TYP
				ON COL.user_type_id = TYP.xusertype
			INNER JOIN [CATALOG].sys.types AS UTY
				ON COL.user_type_id = UTY.user_type_id
			INNER JOIN [CATALOG].sys.schemas AS TSC
				ON UTY.schema_id = TSC.schema_id
			LEFT OUTER JOIN [CATALOG].sys.all_objects AS DFT
				ON COL.default_object_id = DFT.object_id
			LEFT OUTER JOIN [CATALOG].sys.default_constraints AS DFC
				ON COL.default_object_id = DFC.object_id
			LEFT OUTER JOIN [CATALOG].sys.computed_columns AS CMP
				ON COL.object_id = CMP.object_id
				AND COL.column_id = CMP.column_id
			LEFT OUTER JOIN [CATALOG].sys.identity_columns AS IDC
				ON COL.object_id = IDC.object_id
				AND COL.column_id = IDC.column_id
			LEFT OUTER JOIN [CATALOG].sys.xml_schema_collections AS XSC
				ON COL.xml_collection_id = XSC.xml_collection_id
				AND COL.xml_collection_id <> 0
			LEFT OUTER JOIN [CATALOG].sys.schemas AS XSS
				ON XSC.schema_id = XSS.schema_id
		WHERE TAB.type = ''U''
			AND TAB.is_ms_shipped = 0
			AND TAB.name NOT IN (''__RefactorLog'')
		ORDER BY SCM.name, TAB.name, COL.column_id
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'TABLE_COLUMN'), '')

	-- 3. INDEX (인덱싱된 뷰의 인덱스 포함)
	DECLARE @SQL_INDEX NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				IDX.object_id AS [object_id],
				SCM.name AS [schema_name],
				TAB.name AS [table_name],
				IDX.index_id AS [index_id],
				IDX.name AS [index_name],
				IDX.type,
				IDX.type_desc,
				IDX.is_unique,
				IDX.is_primary_key,
				IDX.has_filter,
				ISNULL(IDX.filter_definition, '''') AS filter_definition,
				IDX.is_unique_constraint,
				PXI.name AS [using_index_name],
				XIX.secondary_type_desc AS [secondary_type_desc]
		FROM [CATALOG].sys.indexes AS IDX
			INNER JOIN [CATALOG].sys.all_objects AS TAB
				ON IDX.object_id = TAB.object_id
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON TAB.schema_id = SCM.schema_id
			LEFT OUTER JOIN [CATALOG].sys.xml_indexes AS XIX
				ON IDX.object_id = XIX.object_id
				AND IDX.index_id = XIX.index_id
			LEFT OUTER JOIN [CATALOG].sys.indexes AS PXI
				ON XIX.object_id = PXI.object_id
				AND XIX.using_xml_index_id = PXI.index_id
		WHERE TAB.type IN (''U'', ''V'')
			AND TAB.is_ms_shipped = 0
			AND TAB.name NOT IN (''__RefactorLog'')
			AND IDX.index_id > 0
			AND IDX.is_hypothetical = 0
		ORDER BY SCM.name, TAB.name, IDX.index_id
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'INDEX'), '')

	-- 4. INDEX_COLUMN
	DECLARE @SQL_INDEX_COLUMN NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				IDX.object_id AS [object_id],
				SCM.name AS [schema_name],
				TAB.name AS [table_name],
				IDX.index_id AS [index_id],
				IDX.name AS [index_name],
				COL.name AS [column_name],
				ICL.index_column_id,
				ICL.column_id,
				ICL.key_ordinal,
				ICL.is_descending_key,
				ICL.is_included_column
		FROM [CATALOG].sys.indexes AS IDX
			INNER JOIN [CATALOG].sys.index_columns AS ICL
				ON IDX.object_id = ICL.object_id
				AND IDX.index_id = ICL.index_id
			INNER JOIN [CATALOG].sys.all_columns AS COL
				ON ICL.object_id = COL.object_id
				AND ICL.column_id = COL.column_id
			INNER JOIN [CATALOG].sys.all_objects AS TAB
				ON IDX.object_id = TAB.object_id
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON TAB.schema_id = SCM.schema_id
		WHERE TAB.type IN (''U'', ''V'')
			AND TAB.is_ms_shipped = 0
			AND TAB.name NOT IN (''__RefactorLog'')
			AND IDX.is_hypothetical = 0
		ORDER BY SCM.name, TAB.name, IDX.index_id, ICL.index_column_id
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'INDEX_COLUMN'), '')

	-- 5. TYPE (테이블 타입)
	DECLARE @SQL_TYPE NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				SCM.name AS [schema_name],
				TYP.name AS [type_name],
				(
					SELECT STRING_AGG(CAST(CNS.definition AS NVARCHAR(MAX)), '', '')
					FROM (
						SELECT	IIF(KEY_CNS.type = ''PK'', ''PRIMARY KEY '', ''UNIQUE '') + KEY_IDX.type_desc COLLATE DATABASE_DEFAULT + '' ('' +
								(
									SELECT STRING_AGG(QUOTENAME(KEY_COL.name) COLLATE DATABASE_DEFAULT + IIF(KEY_ICL.is_descending_key = 1, '' DESC'', '' ASC''), '', '')
											WITHIN GROUP (ORDER BY KEY_ICL.key_ordinal)
									FROM [CATALOG].sys.index_columns AS KEY_ICL
										INNER JOIN [CATALOG].sys.columns AS KEY_COL
											ON KEY_ICL.object_id = KEY_COL.object_id
											AND KEY_ICL.column_id = KEY_COL.column_id
									WHERE KEY_ICL.object_id = KEY_IDX.object_id
										AND KEY_ICL.index_id = KEY_IDX.index_id
										AND KEY_ICL.key_ordinal > 0
								) + '')'' AS definition
						FROM [CATALOG].sys.key_constraints AS KEY_CNS
							INNER JOIN [CATALOG].sys.indexes AS KEY_IDX
								ON KEY_CNS.parent_object_id = KEY_IDX.object_id
								AND KEY_CNS.unique_index_id = KEY_IDX.index_id
						WHERE KEY_CNS.parent_object_id = TYP.type_table_object_id
						UNION ALL
						SELECT ''CHECK '' + CHK.definition COLLATE DATABASE_DEFAULT
						FROM [CATALOG].sys.check_constraints AS CHK
						WHERE CHK.parent_object_id = TYP.type_table_object_id
					) AS CNS
				) AS [constraint_definition]
		FROM [CATALOG].sys.table_types AS TYP
			INNER JOIN [CATALOG].sys.schemas AS SCM
			ON SCM.schema_id = TYP.schema_id
		WHERE TYP.is_user_defined = 1
		ORDER BY SCM.name, TYP.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'TYPE'), '')

	-- 6. TYPE_COLUMN
	DECLARE @SQL_TYPE_COLUMN NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				SCM.name AS [schema_name],
				TYP.name AS [type_name],
				COL.column_id,
				COL.name AS [column_name],
				STP.name AS [data_type],
				COL.max_length AS [data_length],
				COL.is_nullable AS [is_nullable],
				COL.[precision] AS [precision],
				COL.[scale] AS [scale],
				COL.collation_name AS [collation_name],
				COL.is_identity AS [is_identity],
				CAST(IDC.seed_value AS NVARCHAR(50)) AS [identity_seed],
				CAST(IDC.increment_value AS NVARCHAR(50)) AS [identity_increment],
				DFC.definition AS [default_definition],
				CMP.definition AS [computed_definition],
				IIF(UTY.is_user_defined = 1, USC.name, NULL) AS [user_type_schema_name],
				IIF(UTY.is_user_defined = 1, UTY.name, NULL) AS [user_type_name]
		FROM [CATALOG].sys.table_types AS TYP
			INNER JOIN [CATALOG].sys.columns AS COL
				ON TYP.type_table_object_id = COL.object_id
			INNER JOIN [CATALOG].sys.systypes AS STP
				ON STP.xusertype = COL.system_type_id
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON SCM.schema_id = TYP.schema_id
			INNER JOIN [CATALOG].sys.types AS UTY
				ON COL.user_type_id = UTY.user_type_id
			INNER JOIN [CATALOG].sys.schemas AS USC
				ON UTY.schema_id = USC.schema_id
			LEFT OUTER JOIN [CATALOG].sys.identity_columns AS IDC
				ON COL.object_id = IDC.object_id
				AND COL.column_id = IDC.column_id
			LEFT OUTER JOIN [CATALOG].sys.default_constraints AS DFC
				ON COL.default_object_id = DFC.object_id
			LEFT OUTER JOIN [CATALOG].sys.computed_columns AS CMP
				ON COL.object_id = CMP.object_id
				AND COL.column_id = CMP.column_id
		WHERE TYP.is_user_defined = 1
		ORDER BY SCM.name, TYP.name, COL.column_id
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'TYPE_COLUMN'), '')

	-- 7. PROCEDURE
	DECLARE @SQL_PROCEDURE NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, '
		SET @OutputXML = (
			SELECT 1 AS Tag, NULL AS Parent,
				PCD.object_id AS [PROCEDURE!1!object_id!Element],
				SCM.name AS [PROCEDURE!1!schema_name!Element],
				PCD.name AS [PROCEDURE!1!procedure_name!Element],
				SMD.definition AS [PROCEDURE!1!procedure_definition!cdata]
			FROM [CATALOG].sys.procedures AS PCD
				INNER JOIN [CATALOG].sys.sql_modules AS SMD
					ON PCD.object_id = SMD.object_id
				INNER JOIN [CATALOG].sys.schemas AS SCM
					ON PCD.schema_id = SCM.schema_id
			WHERE PCD.is_ms_shipped = 0
			ORDER BY [PROCEDURE!1!procedure_name!Element]
			FOR XML EXPLICIT, ROOT(''PROCEDURE_LIST'')
		)
		',
		'
		SELECT
				PCD.object_id AS [object_id],
				SCM.name AS [schema_name],
				PCD.name AS [procedure_name],
				SMD.definition AS procedure_definition
		FROM
			[CATALOG].sys.procedures AS PCD
			INNER JOIN [CATALOG].sys.sql_modules AS SMD
				ON PCD.object_id = SMD.object_id
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON PCD.schema_id = SCM.schema_id
		WHERE PCD.is_ms_shipped = 0
		ORDER BY PCD.name
		'
		)

	-- 8. FUNCTION
	DECLARE @SQL_FUNCTION NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				FTN.object_id AS object_id,
				SCM.name AS schema_name,
				FTN.name AS function_name,
				SMD.definition AS function_definition
		FROM
			[CATALOG].sys.all_objects AS FTN
			INNER JOIN [CATALOG].sys.sql_modules AS SMD
				ON FTN.object_id = SMD.object_id
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON FTN.schema_id = SCM.schema_id
		WHERE FTN.type IN (N''FN'', N''IF'', N''TF'', N''FS'', N''FT'')
			AND FTN.is_ms_shipped = 0
		ORDER BY SCM.name, FTN.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'FUNCTION'), '')

	-- 9. SEQUENCE
	DECLARE @SQL_SEQUENCE NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				SQC.object_id AS [object_id],
				SCM.name AS [schema_name],
				SQC.name AS [sequence_name],
				TYP.name AS [data_type],
				SQC.start_value,
				SQC.increment,
				SQC.minimum_value,
				SQC.maximum_value,
				SQC.cache_size,
				SQC.is_cycling,
				SQC.is_cached,
				TSC.name AS [type_schema_name],
				SQC.[precision] AS [precision],
				SQC.[scale] AS [scale]
		FROM
			[CATALOG].sys.sequences AS SQC
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON SQC.schema_id = SCM.schema_id
			INNER JOIN [CATALOG].sys.systypes AS TYP
				ON SQC.user_type_id = TYP.xusertype
			INNER JOIN [CATALOG].sys.types AS STY
				ON SQC.user_type_id = STY.user_type_id
			INNER JOIN [CATALOG].sys.schemas AS TSC
				ON STY.schema_id = TSC.schema_id
		WHERE SQC.is_ms_shipped = 0
		ORDER BY SCM.name, SQC.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'SEQUENCE'), '')

	-- 10. TRIGGER (테이블/뷰의 DML 트리거)
	DECLARE @SQL_TRIGGER NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				FTN.object_id AS [object_id],
				SCM.name AS [schema_name],
				FTN.name AS [trigger_name],
				SMD.definition AS [trigger_definition],
				PSC.name AS [parent_schema_name],
				PAR.name AS [parent_name],
				TRG.is_disabled AS [is_disabled]
		FROM
			[CATALOG].sys.all_objects AS FTN
			INNER JOIN [CATALOG].sys.sql_modules AS SMD
				ON FTN.object_id = SMD.object_id
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON FTN.schema_id = SCM.schema_id
			INNER JOIN [CATALOG].sys.triggers AS TRG
				ON FTN.object_id = TRG.object_id
			LEFT OUTER JOIN [CATALOG].sys.all_objects AS PAR
				ON TRG.parent_id = PAR.object_id
			LEFT OUTER JOIN [CATALOG].sys.schemas AS PSC
				ON PAR.schema_id = PSC.schema_id
		WHERE FTN.type = ''TR''
			AND FTN.is_ms_shipped = 0
		ORDER BY SCM.name, FTN.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'TRIGGER'), '')

	-- 11. SCHEMA (dbo, guest, INFORMATION_SCHEMA, sys, 고정 역할 스키마 제외)
	DECLARE @SQL_SCHEMA NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				SCM.name AS [schema_name],
				PRN.name AS [owner_name]
		FROM [CATALOG].sys.schemas AS SCM
			LEFT OUTER JOIN [CATALOG].sys.database_principals AS PRN
				ON SCM.principal_id = PRN.principal_id
		WHERE SCM.schema_id BETWEEN 5 AND 16383
		ORDER BY SCM.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'SCHEMA'), '')

	-- 12. ALIAS_TYPE (CREATE TYPE ... FROM 기본타입)
	DECLARE @SQL_ALIAS_TYPE NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				SCM.name AS [schema_name],
				TYP.name AS [type_name],
				BTY.name AS [base_type],
				TYP.max_length AS [max_length],
				TYP.[precision] AS [precision],
				TYP.[scale] AS [scale],
				TYP.is_nullable AS [is_nullable]
		FROM [CATALOG].sys.types AS TYP
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON TYP.schema_id = SCM.schema_id
			INNER JOIN [CATALOG].sys.types AS BTY
				ON TYP.system_type_id = BTY.user_type_id
		WHERE TYP.is_user_defined = 1
			AND TYP.is_table_type = 0
			AND TYP.is_assembly_type = 0
		ORDER BY SCM.name, TYP.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'ALIAS_TYPE'), '')

	-- 13. VIEW
	DECLARE @SQL_VIEW NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				VEW.object_id AS [object_id],
				SCM.name AS [schema_name],
				VEW.name AS [view_name],
				SMD.definition AS [view_definition]
		FROM [CATALOG].sys.views AS VEW
			INNER JOIN [CATALOG].sys.sql_modules AS SMD
				ON VEW.object_id = SMD.object_id
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON VEW.schema_id = SCM.schema_id
		WHERE VEW.is_ms_shipped = 0
			AND SMD.definition IS NOT NULL
		ORDER BY SCM.name, VEW.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'VIEW'), '')

	-- 14. FOREIGN_KEY
	DECLARE @SQL_FOREIGN_KEY NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				FRK.object_id AS [object_id],
				SCM.name AS [schema_name],
				TAB.name AS [table_name],
				FRK.name AS [fk_name],
				(
					SELECT STRING_AGG(QUOTENAME(COL.name) COLLATE DATABASE_DEFAULT, '', '') WITHIN GROUP (ORDER BY FKC.constraint_column_id)
					FROM [CATALOG].sys.foreign_key_columns AS FKC
						INNER JOIN [CATALOG].sys.columns AS COL
							ON FKC.parent_object_id = COL.object_id
							AND FKC.parent_column_id = COL.column_id
					WHERE FKC.constraint_object_id = FRK.object_id
				) AS [column_list],
				RSC.name AS [ref_schema_name],
				RTB.name AS [ref_table_name],
				(
					SELECT STRING_AGG(QUOTENAME(COL.name) COLLATE DATABASE_DEFAULT, '', '') WITHIN GROUP (ORDER BY FKC.constraint_column_id)
					FROM [CATALOG].sys.foreign_key_columns AS FKC
						INNER JOIN [CATALOG].sys.columns AS COL
							ON FKC.referenced_object_id = COL.object_id
							AND FKC.referenced_column_id = COL.column_id
					WHERE FKC.constraint_object_id = FRK.object_id
				) AS [ref_column_list],
				REPLACE(FRK.delete_referential_action_desc, ''_'', '' '') AS [delete_action],
				REPLACE(FRK.update_referential_action_desc, ''_'', '' '') AS [update_action],
				FRK.is_disabled AS [is_disabled],
				FRK.is_not_trusted AS [is_not_trusted],
				FRK.is_not_for_replication AS [is_not_for_replication]
		FROM [CATALOG].sys.foreign_keys AS FRK
			INNER JOIN [CATALOG].sys.tables AS TAB
				ON FRK.parent_object_id = TAB.object_id
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON TAB.schema_id = SCM.schema_id
			INNER JOIN [CATALOG].sys.tables AS RTB
				ON FRK.referenced_object_id = RTB.object_id
			INNER JOIN [CATALOG].sys.schemas AS RSC
				ON RTB.schema_id = RSC.schema_id
		WHERE FRK.is_ms_shipped = 0
		ORDER BY SCM.name, TAB.name, FRK.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'FOREIGN_KEY'), '')

	-- 15. CHECK_CONSTRAINT (테이블의 CHECK 제약, 테이블 타입의 CHECK 는 TYPE 에 포함)
	DECLARE @SQL_CHECK_CONSTRAINT NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				CHK.object_id AS [object_id],
				SCM.name AS [schema_name],
				TAB.name AS [table_name],
				CHK.name AS [constraint_name],
				CHK.definition AS [check_definition],
				CHK.is_disabled AS [is_disabled],
				CHK.is_not_trusted AS [is_not_trusted],
				CHK.is_not_for_replication AS [is_not_for_replication]
		FROM [CATALOG].sys.check_constraints AS CHK
			INNER JOIN [CATALOG].sys.tables AS TAB
				ON CHK.parent_object_id = TAB.object_id
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON TAB.schema_id = SCM.schema_id
		WHERE TAB.is_ms_shipped = 0
			AND TAB.name NOT IN (''__RefactorLog'')
		ORDER BY SCM.name, TAB.name, CHK.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'CHECK_CONSTRAINT'), '')

	-- 16. XML_SCHEMA_COLLECTION (sys 스키마의 기본 컬렉션 제외)
	DECLARE @SQL_XML_SCHEMA_COLLECTION NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				SCM.name AS [schema_name],
				XSC.name AS [collection_name],
				CONVERT(NVARCHAR(MAX), XML_SCHEMA_NAMESPACE(SCM.name, XSC.name)) AS [collection_definition]
		FROM [CATALOG].sys.xml_schema_collections AS XSC
			INNER JOIN [CATALOG].sys.schemas AS SCM
				ON XSC.schema_id = SCM.schema_id
		WHERE XSC.xml_collection_id > 65535
		ORDER BY SCM.name, XSC.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'XML_SCHEMA_COLLECTION'), '')

	-- 17. DATABASE_TRIGGER (ON DATABASE DDL 트리거. sys.all_objects 에 없으므로 sys.triggers 에서 가져온다)
	DECLARE @SQL_DATABASE_TRIGGER NVARCHAR(MAX) =  IIF(@OutputAsXML = 1, 'SET @OutputXML = (', '') + '
		SELECT
				TRG.object_id AS [object_id],
				TRG.name AS [trigger_name],
				SMD.definition AS [trigger_definition],
				TRG.is_disabled AS [is_disabled]
		FROM [CATALOG].sys.triggers AS TRG
			INNER JOIN [CATALOG].sys.sql_modules AS SMD
				ON TRG.object_id = SMD.object_id
		WHERE TRG.parent_class = 0
			AND TRG.is_ms_shipped = 0
			AND SMD.definition IS NOT NULL
		ORDER BY TRG.name
		'
		+ IIF(@OutputAsXML = 1, REPLACE(@ClauseAsXML + ')', '[OBJECT_TYPE]', 'DATABASE_TRIGGER'), '')


	INSERT INTO @SQL_BY_OBJECT_TYPE VALUES
	(@SQL_TABLE),
	(@SQL_TABLE_COLUMN),
	(@SQL_INDEX),
	(@SQL_INDEX_COLUMN),
	(@SQL_TYPE),
	(@SQL_TYPE_COLUMN),
	(@SQL_PROCEDURE),
	(@SQL_FUNCTION),
	(@SQL_SEQUENCE),
	(@SQL_TRIGGER),
	(@SQL_SCHEMA),
	(@SQL_ALIAS_TYPE),
	(@SQL_VIEW),
	(@SQL_FOREIGN_KEY),
	(@SQL_CHECK_CONSTRAINT),
	(@SQL_XML_SCHEMA_COLLECTION),
	(@SQL_DATABASE_TRIGGER)

	DECLARE @ParmDefinition NVARCHAR(MAX) = '
		@CatalogName NVARCHAR(MAX)
		'
		+ IIF(@OutputAsXML = 1, ', @OutputXML XML OUTPUT', '')


	BEGIN TRY

		IF @ObjectType NOT BETWEEN 1 AND (SELECT COUNT(*) FROM @SQL_BY_OBJECT_TYPE)
			RETURN @ERROR_INVALID_TYPE

		DECLARE @SQL NVARCHAR(MAX) = REPLACE(
			(SELECT query FROM @SQL_BY_OBJECT_TYPE WHERE object_type = @ObjectType),
			'[CATALOG]',
			QUOTENAME(@CatalogName)
		)

		-- 대상 카탈로그 컨텍스트에서 실행
		DECLARE @ExecProc NVARCHAR(400) = QUOTENAME(@CatalogName) + N'.sys.sp_executesql'

		IF @OutputAsXML = 1
		BEGIN
			EXEC @ExecProc
				@SQL,
				@ParmDefinition,
				@CatalogName		= @CatalogName,
				@OutputXML			= @OutputXML	OUTPUT
		END
		ELSE
		BEGIN
			EXEC @ExecProc
				@SQL,
				@ParmDefinition,
				@CatalogName		= @CatalogName
		END

		RETURN @ERROR_SQL_SUCCESS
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

		RETURN @ERROR_SQL_EXCEPTION
	END CATCH
END
GO

/*	TEST CODE
DECLARE @OutputXML XML
EXEC uspGetSchemaObjectByType
	N'CommonDB',
	8,
	1,
	@OutputXML OUTPUT

	SELECT @OutputXML
*/
