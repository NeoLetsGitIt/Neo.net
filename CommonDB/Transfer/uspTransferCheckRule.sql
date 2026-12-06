-- [Transfer] 이전 규칙 검사 (규칙 ↔ 대상 DB 스키마)
--   issue_type
--     UNLISTED    : DB 에 있는데 규칙에 없는 테이블 (@CheckUnlisted = 1. 옮기지 않을 테이블은 EXCLUDE 로 등록)
--     NO_TABLE    : 규칙에 있는데 DB 에 없는 테이블 (EXCLUDE 제외)
--     NO_COLUMN   : key / owner / replace / merge / init 에 쓴 컬럼이 없음
--     BAD_LIST    : 목록 속성 형식 오류, 알 수 없는 merge 함수, 분류에 맞지 않는 속성
--     BAD_REFFER  : reffer 대상 규칙이 없음 / 대상 테이블의 첫 PK 컬럼이 정수형이 아님
--     REFFER_LOOP : 참조가 순환함
--     NO_PK       : INSERT-BY-REFERRING / MERGE(merge_on 없음) 인데 PK 가 없음
--     BAD_TYPE    : JSON 으로 옮길 수 없는 컬럼 타입 (sql_variant, CLR 타입)
--   호출자가 #TransferCheck 를 만들어 두면 거기에 채우고, 없으면 결과셋으로 돌려준다.
--     CREATE TABLE #TransferCheck (issue_type VARCHAR(20) COLLATE DATABASE_DEFAULT, schema_name SYSNAME COLLATE DATABASE_DEFAULT NULL,
--         table_name SYSNAME COLLATE DATABASE_DEFAULT NULL, execute_type VARCHAR(30) COLLATE DATABASE_DEFAULT NULL, detail NVARCHAR(2000) COLLATE DATABASE_DEFAULT NULL);
--   반환: 0 문제 없음, 1 예외, 2 잘못된 인자, 3 규칙 없음, 4 문제 있음
CREATE PROCEDURE [dbo].[uspTransferCheckRule]
	@RuleSet		NVARCHAR(100),
	@DatabaseName	SYSNAME		= NULL,		-- NULL = 이 DB
	@CheckUnlisted	BIT			= 1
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
			@ERROR_NOT_FOUND		INT = 3,
			@ERROR_RULE_ISSUE		INT = 4;
	--################################################

	SET @DatabaseName = ISNULL(@DatabaseName, DB_NAME());

	IF NOT EXISTS (SELECT 1 FROM dbo.TransferRule WHERE rule_set = @RuleSet)
	BEGIN
		RAISERROR(N'등록된 규칙이 없습니다: %s', 16, 1, @RuleSet);
		RETURN @ERROR_NOT_FOUND;
	END
	IF DATABASEPROPERTYEX(@DatabaseName, 'Status') IS NULL OR DATABASEPROPERTYEX(@DatabaseName, 'Status') <> 'ONLINE'
	BEGIN
		RAISERROR(N'온라인 상태의 데이터베이스가 아닙니다: %s', 16, 1, @DatabaseName);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		CREATE TABLE #TransferColumn
		(
			schema_name		SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			table_name		SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			column_id		INT				NOT NULL,
			column_name		SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			type_name		SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			type_text		NVARCHAR(300)	COLLATE DATABASE_DEFAULT NOT NULL,
			is_nullable		BIT, is_identity BIT, is_computed BIT, is_rowversion BIT, is_binary BIT, is_supported BIT,
			pk_ordinal		INT				NULL
		);
		EXEC dbo.uspTransferTableSchema @DatabaseName;

		CREATE TABLE #issue
		(
			issue_type		VARCHAR(20)		COLLATE DATABASE_DEFAULT NOT NULL,
			schema_name		SYSNAME			COLLATE DATABASE_DEFAULT NULL,
			table_name		SYSNAME			COLLATE DATABASE_DEFAULT NULL,
			execute_type	VARCHAR(30)		COLLATE DATABASE_DEFAULT NULL,
			detail			NVARCHAR(2000)	COLLATE DATABASE_DEFAULT NULL
		);

		SELECT	r.rule_id, r.schema_name, r.table_name, r.execute_type, r.key_column, r.reffer_to,
				r.replace_list, r.merge_list, r.merge_on, r.init_list,
				owner_column	= ISNULL(r.owner_column, IIF(r.execute_type IN ('INSERT-BY-OWNER', 'MERGE'), r.key_column, NULL)),
				has_table		= CAST(IIF(EXISTS (SELECT 1 FROM #TransferColumn AS c WHERE c.schema_name = r.schema_name AND c.table_name = r.table_name), 1, 0) AS BIT),
				lvl				= CAST(NULL AS INT)
		INTO	#r
		FROM	dbo.TransferRule AS r
		WHERE	r.rule_set = @RuleSet;

		-- 참조 대상 규칙 (reffer 는 'table' 또는 'schema.table')
		SELECT	r.rule_id, target_rule_id = t.rule_id
		INTO	#ref
		FROM	#r AS r
		JOIN	#r AS t
				ON  (t.table_name = r.reffer_to OR t.schema_name + N'.' + t.table_name = r.reffer_to)
				AND t.execute_type <> 'EXCLUDE'
		WHERE	r.execute_type = 'INSERT-BY-REFERRING';

		-- UNLISTED / NO_TABLE
		IF @CheckUnlisted = 1
			INSERT	#issue (issue_type, schema_name, table_name, detail)
			SELECT	DISTINCT 'UNLISTED', c.schema_name, c.table_name, N'규칙에 없는 테이블 (옮기지 않으면 EXCLUDE 로 등록)'
			FROM	#TransferColumn AS c
			WHERE	NOT EXISTS (SELECT 1 FROM #r AS r WHERE r.schema_name = c.schema_name AND r.table_name = c.table_name);

		INSERT	#issue (issue_type, schema_name, table_name, execute_type, detail)
		SELECT	'NO_TABLE', schema_name, table_name, execute_type, N'DB 에 없는 테이블: ' + QUOTENAME(@DatabaseName)
		FROM	#r
		WHERE	has_table = 0 AND execute_type <> 'EXCLUDE';

		-- NO_COLUMN
		WITH cols AS
		(
			SELECT rule_id, src = N'key', col = key_column FROM #r WHERE key_column IS NOT NULL AND execute_type <> 'EXCLUDE'
			UNION ALL
			SELECT rule_id, N'owner', owner_column FROM #r WHERE owner_column IS NOT NULL AND execute_type <> 'EXCLUDE'
			UNION ALL
			SELECT r.rule_id, N'replace', l.column_name FROM #r AS r CROSS APPLY dbo.ufnTransferSplitList(r.replace_list) AS l WHERE l.is_valid = 1
			UNION ALL
			SELECT r.rule_id, N'merge', l.column_name FROM #r AS r CROSS APPLY dbo.ufnTransferSplitList(r.merge_list) AS l WHERE l.is_valid = 1
			UNION ALL
			SELECT r.rule_id, N'init', l.column_name FROM #r AS r CROSS APPLY dbo.ufnTransferSplitList(r.init_list) AS l WHERE l.is_valid = 1 AND UPPER(r.init_list) <> N'DELETE'
		)
		INSERT	#issue (issue_type, schema_name, table_name, execute_type, detail)
		SELECT	'NO_COLUMN', r.schema_name, r.table_name, r.execute_type, x.src + N' 컬럼이 없음: ' + x.col
		FROM	cols AS x
		JOIN	#r AS r ON r.rule_id = x.rule_id
		WHERE	r.has_table = 1
		AND		NOT EXISTS (SELECT 1 FROM #TransferColumn AS c
							WHERE c.schema_name = r.schema_name AND c.table_name = r.table_name AND c.column_name = x.col);

		-- BAD_LIST
		WITH lists AS
		(
			SELECT r.rule_id, src = N'replace', l.item, l.is_valid, func = NULL FROM #r AS r CROSS APPLY dbo.ufnTransferSplitList(r.replace_list) AS l
			UNION ALL
			SELECT r.rule_id, N'merge', l.item, l.is_valid, UPPER(l.expression) FROM #r AS r CROSS APPLY dbo.ufnTransferSplitList(r.merge_list) AS l
			UNION ALL
			SELECT r.rule_id, N'init', l.item, l.is_valid, NULL FROM #r AS r CROSS APPLY dbo.ufnTransferSplitList(r.init_list) AS l WHERE UPPER(r.init_list) <> N'DELETE'
		)
		INSERT	#issue (issue_type, schema_name, table_name, execute_type, detail)
		SELECT	'BAD_LIST', r.schema_name, r.table_name, r.execute_type,
				x.src + IIF(x.is_valid = 0, N' 항목 형식 오류 (col:식): ', N' 함수는 SUM / LEAST / GREATEST 만 가능: ') + x.item
		FROM	lists AS x
		JOIN	#r AS r ON r.rule_id = x.rule_id
		WHERE	x.is_valid = 0 OR (x.src = N'merge' AND x.func NOT IN (N'SUM', N'LEAST', N'GREATEST'));

		INSERT	#issue (issue_type, schema_name, table_name, execute_type, detail)
		SELECT	'BAD_LIST', schema_name, table_name, execute_type, v.msg
		FROM	#r
		CROSS APPLY (
			SELECT N'merge / merge_on / init 은 MERGE 에서만 사용' WHERE execute_type <> 'MERGE' AND (merge_list IS NOT NULL OR merge_on IS NOT NULL OR init_list IS NOT NULL)
			UNION ALL
			SELECT N'reffer 는 INSERT-BY-REFERRING 에서만 사용' WHERE execute_type <> 'INSERT-BY-REFERRING' AND reffer_to IS NOT NULL
			UNION ALL
			SELECT N'replace / owner 는 옮기는 분류(INSERT-* / MERGE)에서만 사용' WHERE execute_type IN ('DELETE', 'EXCLUDE') AND (replace_list IS NOT NULL OR owner_column IS NOT NULL)
		) AS v(msg);

		-- BAD_REFFER
		INSERT	#issue (issue_type, schema_name, table_name, execute_type, detail)
		SELECT	'BAD_REFFER', r.schema_name, r.table_name, r.execute_type, N'reffer 대상 규칙이 없음 (EXCLUDE 제외): ' + r.reffer_to
		FROM	#r AS r
		WHERE	r.execute_type = 'INSERT-BY-REFERRING'
		AND		NOT EXISTS (SELECT 1 FROM #ref AS f WHERE f.rule_id = r.rule_id);

		INSERT	#issue (issue_type, schema_name, table_name, execute_type, detail)
		SELECT	DISTINCT 'BAD_REFFER', t.schema_name, t.table_name, t.execute_type,
				N'참조되는 테이블의 첫 PK 컬럼이 없거나 정수형이 아님 (참조 키는 BIGINT): ' + ISNULL(pk.column_name + N' ' + pk.type_name, N'PK 없음')
		FROM	#ref AS f
		JOIN	#r AS t ON t.rule_id = f.target_rule_id
		OUTER APPLY (SELECT c.column_name, c.type_name FROM #TransferColumn AS c
					 WHERE c.schema_name = t.schema_name AND c.table_name = t.table_name AND c.pk_ordinal = 1) AS pk
		WHERE	t.has_table = 1
		AND		ISNULL(pk.type_name, N'') NOT IN (N'bigint', N'int', N'smallint', N'tinyint');

		-- REFFER_LOOP (참조 단계를 매겨 보고 끝까지 못 매긴 것)
		DECLARE @Lvl INT = 0, @Changed INT = 1;
		UPDATE #r SET lvl = 0 WHERE execute_type <> 'INSERT-BY-REFERRING';
		WHILE @Changed > 0 AND @Lvl < 100
		BEGIN
			SET @Lvl += 1;
			UPDATE	r
			SET		lvl = @Lvl
			FROM	#r AS r
			WHERE	r.lvl IS NULL
			AND		EXISTS (SELECT 1 FROM #ref AS f WHERE f.rule_id = r.rule_id)
			AND		NOT EXISTS (SELECT 1 FROM #ref AS f JOIN #r AS t ON t.rule_id = f.target_rule_id
								WHERE f.rule_id = r.rule_id AND (t.lvl IS NULL OR t.lvl = @Lvl));
			SET @Changed = @@ROWCOUNT;
		END

		INSERT	#issue (issue_type, schema_name, table_name, execute_type, detail)
		SELECT	'REFFER_LOOP', r.schema_name, r.table_name, r.execute_type, N'참조가 순환함: ' + r.reffer_to
		FROM	#r AS r
		WHERE	r.lvl IS NULL
		AND		EXISTS (SELECT 1 FROM #ref AS f WHERE f.rule_id = r.rule_id);

		-- NO_PK
		INSERT	#issue (issue_type, schema_name, table_name, execute_type, detail)
		SELECT	'NO_PK', r.schema_name, r.table_name, r.execute_type, N'PK 가 없어 MERGE 조건을 만들 수 없음' + IIF(r.execute_type = 'MERGE', N' (merge_on 지정 필요)', N'')
		FROM	#r AS r
		WHERE	r.has_table = 1
		AND		(r.execute_type = 'INSERT-BY-REFERRING' OR (r.execute_type = 'MERGE' AND r.merge_on IS NULL))
		AND		NOT EXISTS (SELECT 1 FROM #TransferColumn AS c WHERE c.schema_name = r.schema_name AND c.table_name = r.table_name AND c.pk_ordinal IS NOT NULL);

		-- BAD_TYPE
		INSERT	#issue (issue_type, schema_name, table_name, execute_type, detail)
		SELECT	DISTINCT 'BAD_TYPE', r.schema_name, r.table_name, r.execute_type, N'JSON 으로 옮길 수 없는 컬럼 타입: ' + c.column_name + N' ' + c.type_name
		FROM	#r AS r
		JOIN	#TransferColumn AS c ON c.schema_name = r.schema_name AND c.table_name = r.table_name
		WHERE	r.execute_type IN ('INSERT-BY-KEY', 'INSERT-BY-OWNER', 'INSERT-BY-REFERRING', 'MERGE')
		AND		c.is_supported = 0 AND c.is_computed = 0;

		IF OBJECT_ID(N'tempdb..#TransferCheck') IS NOT NULL
			INSERT	#TransferCheck (issue_type, schema_name, table_name, execute_type, detail)
			SELECT	issue_type, schema_name, table_name, execute_type, detail FROM #issue;
		ELSE
			SELECT	rule_set = @RuleSet, database_name = @DatabaseName, issue_type, schema_name, table_name, execute_type, detail
			FROM	#issue
			ORDER BY issue_type, schema_name, table_name, execute_type, detail;

		IF EXISTS (SELECT 1 FROM #issue)
		BEGIN
			DECLARE @IssueCount INT = (SELECT COUNT(*) FROM #issue);
			PRINT CONCAT(N'규칙 문제 ', @IssueCount, N'건: ', @RuleSet, N' / ', @DatabaseName);
			RETURN @ERROR_RULE_ISSUE;
		END

		RETURN @ERROR_SQL_SUCCESS;
	END TRY
	BEGIN CATCH
		IF XACT_STATE() <> 0 AND @INIT_TRANCOUNT = 0
			ROLLBACK;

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

		RETURN @ERROR_SQL_EXCEPTION;
	END CATCH
END
GO

/* TEST CODE
EXEC dbo.uspTransferCheckRule N'CHARACTER', N'GameDB'
EXEC dbo.uspTransferCheckRule N'CHARACTER', N'GameDB', @CheckUnlisted = 0
*/
