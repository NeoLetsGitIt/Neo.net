-- [Transfer] 규칙으로 이전 쿼리를 만들어 dbo.TransferMetaData 에 저장 (rule_set 통째로 교체)
--   1) uspTransferCheckRule 로 규칙을 검사한다. 문제가 있으면 목록을 돌려주고 멈춘다 (RETURN 4).
--   2) 규칙마다 export / reffer / import / clean 쿼리를 만든다.
--        컬럼은 계산 컬럼과 rowversion 을 뺀 전부. OPENJSON WITH 타입은 카탈로그 그대로 (decimal 정밀도, (n)varchar(max) 포함).
--        IDENTITY 컬럼: 다른 규칙이 참조하지 않는 INSERT-* 테이블은 그 컬럼을 빼고 넣어 대상에서 새 값을 받는다 (대상의 기존 행과 겹치지 않게).
--                       참조되는 테이블이나 MERGE 는 값을 지켜야 하므로 import 를 SET IDENTITY_INSERT ON/OFF 로 감싼다.
--        MERGE 의 SUM 은 숫자면 더하고(NULL = 0), 날짜면 원본의 남은 시간(원본 - 지금, 0 이상)을 대상에 더한다.
--   3) 만든 쿼리를 빈 범위(키 없음, 빈 JSON)로 실제 실행해 컴파일 오류를 잡는다 (쓰기 쿼리는 트랜잭션 안에서 실행 후 롤백).
--      실패한 쿼리가 있으면 BUILD_ERROR 목록을 돌려주고 저장하지 않는다 (RETURN 5).
--   @Debug = 1 이면 만든 쿼리를 결과셋으로 보여주고 저장하지 않는다.
--   모든 쿼리의 파라미터 정의는 같다:
--     @OwnerKey BIGINT, @NewOwnerKey BIGINT, @Options NVARCHAR(4000), @JsonData NVARCHAR(MAX), @JsonOut NVARCHAR(MAX) OUTPUT, @RowCount INT OUTPUT
--   반환: 0 성공, 1 예외, 2 잘못된 인자, 3 규칙 없음, 4 규칙 문제, 5 쿼리 검증 실패
CREATE PROCEDURE [dbo].[uspTransferBuildMetaData]
	@RuleSet		NVARCHAR(100),
	@DatabaseName	SYSNAME		= NULL,		-- NULL = 이 DB
	@CheckUnlisted	BIT			= 1,
	@Debug			BIT			= 0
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
			@ERROR_RULE_ISSUE		INT = 4,
			@ERROR_BUILD_FAILED		INT = 5;
	--################################################

	DECLARE @rc INT, @IssueCount INT;

	SET @DatabaseName = ISNULL(@DatabaseName, DB_NAME());

	IF @@TRANCOUNT > 0
	BEGIN
		RAISERROR(N'트랜잭션 안에서는 실행할 수 없습니다 (쿼리 검증을 개별 트랜잭션으로 롤백함).', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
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

	-- 1) 규칙 검사
	CREATE TABLE #TransferCheck
	(
		issue_type		VARCHAR(20)		COLLATE DATABASE_DEFAULT NOT NULL,
		schema_name		SYSNAME			COLLATE DATABASE_DEFAULT NULL,
		table_name		SYSNAME			COLLATE DATABASE_DEFAULT NULL,
		execute_type	VARCHAR(30)		COLLATE DATABASE_DEFAULT NULL,
		detail			NVARCHAR(2000)	COLLATE DATABASE_DEFAULT NULL
	);

	EXEC @rc = dbo.uspTransferCheckRule @RuleSet, @DatabaseName, @CheckUnlisted;
	IF @rc <> 0
	BEGIN
		SELECT	rule_set = @RuleSet, database_name = @DatabaseName, issue_type, schema_name, table_name, execute_type, detail
		FROM	#TransferCheck
		ORDER BY issue_type, schema_name, table_name, execute_type, detail;

		SET @IssueCount = (SELECT COUNT(*) FROM #TransferCheck);
		RAISERROR(N'규칙에 문제가 있어 쿼리를 만들지 않았습니다 (%d건). 결과셋을 확인하세요.', 16, 1, @IssueCount);
		RETURN @ERROR_RULE_ISSUE;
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

		-- 2) 규칙 → 처리 순서 (참조 단계, data_key, key)
		SELECT	r.rule_id, r.schema_name, r.table_name, r.execute_type, r.key_column, r.where_and, r.replace_list,
				r.merge_list, r.merge_on, r.init_list, r.reffer_to,
				owner_column	= ISNULL(r.owner_column, IIF(r.execute_type IN ('INSERT-BY-OWNER', 'MERGE'), r.key_column, NULL)),
				data_key		= CAST(IIF(r.schema_name = N'dbo', r.table_name, r.schema_name + N'.' + r.table_name) AS NVARCHAR(300)),
				lvl				= CAST(IIF(r.execute_type = 'INSERT-BY-REFERRING', NULL, 0) AS INT),
				reffer_key		= CAST(NULL AS NVARCHAR(300)),
				is_reffered		= CAST(0 AS BIT)
		INTO	#r
		FROM	dbo.TransferRule AS r
		WHERE	r.rule_set = @RuleSet
		AND		r.execute_type <> 'EXCLUDE';

		SELECT	r.rule_id, target_rule_id = t.rule_id
		INTO	#ref
		FROM	#r AS r
		JOIN	#r AS t ON t.table_name = r.reffer_to OR t.schema_name + N'.' + t.table_name = r.reffer_to
		WHERE	r.execute_type = 'INSERT-BY-REFERRING';

		UPDATE r SET reffer_key = (SELECT TOP (1) t.data_key FROM #ref AS f JOIN #r AS t ON t.rule_id = f.target_rule_id WHERE f.rule_id = r.rule_id) FROM #r AS r;
		UPDATE t SET is_reffered = 1 FROM #r AS t WHERE EXISTS (SELECT 1 FROM #r AS r WHERE r.reffer_key = t.data_key);

		DECLARE @Lvl INT = 0, @Changed INT = 1;
		WHILE @Changed > 0
		BEGIN
			SET @Lvl += 1;
			UPDATE	r
			SET		lvl = @Lvl
			FROM	#r AS r
			WHERE	r.lvl IS NULL
			AND		NOT EXISTS (SELECT 1 FROM #ref AS f JOIN #r AS t ON t.rule_id = f.target_rule_id
								WHERE f.rule_id = r.rule_id AND (t.lvl IS NULL OR t.lvl = @Lvl));
			SET @Changed = @@ROWCOUNT;
		END

		SELECT	process_idx = ROW_NUMBER() OVER (ORDER BY r.lvl, r.data_key, r.key_column, r.execute_type), r.*
		INTO	#p
		FROM	#r AS r;

		CREATE TABLE #m
		(
			process_idx			INT				NOT NULL PRIMARY KEY,
			schema_name			SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			table_name			SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			data_key			NVARCHAR(300)	COLLATE DATABASE_DEFAULT NOT NULL,
			execute_type		VARCHAR(30)		COLLATE DATABASE_DEFAULT NOT NULL,
			key_column			SYSNAME			COLLATE DATABASE_DEFAULT NULL,
			reffer_table		NVARCHAR(300)	COLLATE DATABASE_DEFAULT NULL,
			process_level		INT				NOT NULL,
			query_export		NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL,
			query_reffer		NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL,
			query_import		NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL,
			query_import_check	NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL,
			query_clean			NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL,
			query_clean_check	NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL
		);

		DECLARE	@Idx INT = 0, @Max INT = (SELECT MAX(process_idx) FROM #p),
				@Schema SYSNAME, @Table SYSNAME, @DataKey NVARCHAR(300), @Type VARCHAR(30), @Key SYSNAME, @WhereAnd NVARCHAR(2000),
				@ReplaceList NVARCHAR(2000), @MergeList NVARCHAR(2000), @MergeOn NVARCHAR(2000), @InitList NVARCHAR(2000),
				@Owner SYSNAME, @RefferKey NVARCHAR(300), @IsReffered BIT, @PLevel INT,
				@Obj NVARCHAR(300), @Where NVARCHAR(MAX), @Cols NVARCHAR(MAX), @With NVARCHAR(MAX), @Sel NVARCHAR(MAX),
				@Source NVARCHAR(MAX), @On NVARCHAR(MAX), @InsVals NVARCHAR(MAX), @Upd NVARCHAR(MAX), @Pk1 SYSNAME, @HasIdentity BIT, @NewId BIT,
				@Export NVARCHAR(MAX), @Reffer NVARCHAR(MAX), @Import NVARCHAR(MAX), @ImportCheck NVARCHAR(MAX), @Clean NVARCHAR(MAX), @CleanCheck NVARCHAR(MAX);

		WHILE @Idx < @Max
		BEGIN
			SET @Idx += 1;

			SELECT	@Schema = schema_name, @Table = table_name, @DataKey = data_key, @Type = execute_type, @Key = key_column,
					@WhereAnd = where_and, @ReplaceList = replace_list, @MergeList = merge_list, @MergeOn = merge_on,
					@InitList = init_list, @Owner = owner_column, @RefferKey = reffer_key, @IsReffered = is_reffered, @PLevel = lvl
			FROM	#p
			WHERE	process_idx = @Idx;

			SELECT	@Obj = QUOTENAME(@Schema) + N'.' + QUOTENAME(@Table),
					@Export = NULL, @Reffer = NULL, @Import = NULL, @ImportCheck = NULL, @Clean = NULL, @CleanCheck = NULL,
					@Cols = NULL, @With = NULL, @Sel = NULL, @On = NULL, @InsVals = NULL, @Upd = NULL, @Pk1 = NULL;

			-- 범위 조건
			SET @Where = N' WHERE ' + QUOTENAME(@Key)
				+ CASE @Type
					WHEN 'INSERT-BY-KEY'		THEN N' IN (SELECT key_value FROM #TransferKey)'
					WHEN 'DELETE'				THEN N' IN (SELECT key_value FROM #TransferKey)'
					WHEN 'INSERT-BY-REFERRING'	THEN N' IN (SELECT key_value FROM #TransferRefKey WHERE table_name = N''' + REPLACE(@RefferKey, N'''', N'''''') + N''')'
					ELSE N' = @OwnerKey'
				  END
				+ ISNULL(N' AND (' + @WhereAnd + N')', N'');

			-- 컬럼 (계산 컬럼 / rowversion 제외)
			SELECT	@Cols	= STRING_AGG(CAST(QUOTENAME(c.column_name) AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY c.column_id),
					@With	= STRING_AGG(CAST(QUOTENAME(c.column_name) + N' ' + c.type_text + N' ''$."' + REPLACE(c.column_name, N'''', N'''''') + N'"''' AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY c.column_id),
					@Sel	= STRING_AGG(CAST(
								CASE WHEN rp.expression IS NOT NULL THEN N'(' + rp.expression + N')'
									 WHEN c.column_name = @Owner THEN N'ISNULL(@NewOwnerKey, ' + QUOTENAME(c.column_name) + N')'
									 ELSE QUOTENAME(c.column_name) END
								+ N' AS ' + QUOTENAME(c.column_name) AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY c.column_id),
					@InsVals = STRING_AGG(CAST(N'SOURCE.' + QUOTENAME(c.column_name) AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY c.column_id),
					@HasIdentity = MAX(CAST(c.is_identity AS INT))
			FROM	#TransferColumn AS c
			OUTER APPLY (SELECT TOP (1) l.expression FROM dbo.ufnTransferSplitList(@ReplaceList) AS l
						 WHERE l.is_valid = 1 AND l.column_name = c.column_name ORDER BY l.ordinal) AS rp
			WHERE	c.schema_name = @Schema AND c.table_name = @Table AND c.is_computed = 0 AND c.is_rowversion = 0;

			SELECT	@Pk1 = column_name
			FROM	#TransferColumn
			WHERE	schema_name = @Schema AND table_name = @Table AND pk_ordinal = 1;

			SELECT	@On  = STRING_AGG(CAST(N'TARGET.' + QUOTENAME(column_name) + N' = SOURCE.' + QUOTENAME(column_name) AS NVARCHAR(MAX)), N' AND ') WITHIN GROUP (ORDER BY pk_ordinal)
			FROM	#TransferColumn
			WHERE	schema_name = @Schema AND table_name = @Table AND pk_ordinal IS NOT NULL;

			SET @Source = N'SELECT ' + @Sel + N' FROM OPENJSON(@JsonData) WITH (' + @With + N') AS j';

			-- IDENTITY 컬럼이 있는데 아무도 참조하지 않는 테이블은 대상에서 새 값을 받는다 (원본 값을 넣으면 대상의 기존 행과 겹친다)
			SET @NewId = IIF(@HasIdentity = 1 AND @IsReffered = 0 AND @Type IN ('INSERT-BY-KEY', 'INSERT-BY-OWNER', 'INSERT-BY-REFERRING'), 1, 0);

			-- export / import (옮기는 분류)
			IF @Type IN ('INSERT-BY-KEY', 'INSERT-BY-OWNER', 'INSERT-BY-REFERRING', 'MERGE')
			BEGIN
				SET @Export = N'SET @JsonOut = (SELECT ' + @Cols + N' FROM ' + @Obj + @Where + N' FOR JSON PATH);';
				SET @ImportCheck = N'SELECT @RowCount = COUNT(*) FROM (' + @Source + N') AS x;';

				IF @NewId = 1
					SELECT	@Import = N'INSERT ' + @Obj + N' ('
								+ STRING_AGG(CAST(QUOTENAME(c.column_name) AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY c.column_id)
								+ N') SELECT ' + STRING_AGG(CAST(N'x.' + QUOTENAME(c.column_name) AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY c.column_id)
								+ N' FROM (' + @Source + N') AS x; SET @RowCount = @@ROWCOUNT;'
					FROM	#TransferColumn AS c
					WHERE	c.schema_name = @Schema AND c.table_name = @Table AND c.is_computed = 0 AND c.is_rowversion = 0 AND c.is_identity = 0;
				ELSE IF @Type IN ('INSERT-BY-KEY', 'INSERT-BY-OWNER')
					SET @Import = N'INSERT ' + @Obj + N' (' + @Cols + N') ' + @Source + N'; SET @RowCount = @@ROWCOUNT;';
				ELSE
				BEGIN
					IF @Type = 'MERGE'
					BEGIN
						SET @On = ISNULL(@MergeOn, @On);

						SELECT	@Upd = STRING_AGG(CAST(QUOTENAME(c.column_name) + N' = '
									+ CASE UPPER(mf.expression)
										WHEN N'SUM' THEN
											IIF(c.type_name IN (N'datetime', N'datetime2', N'smalldatetime', N'datetimeoffset', N'date'),
												N'IIF(SOURCE.' + QUOTENAME(c.column_name) + N' > GETDATE(), DATEADD(SECOND, DATEDIFF(SECOND, GETDATE(), SOURCE.' + QUOTENAME(c.column_name)
													+ N'), ISNULL(TARGET.' + QUOTENAME(c.column_name) + N', GETDATE())), TARGET.' + QUOTENAME(c.column_name) + N')',
												N'ISNULL(TARGET.' + QUOTENAME(c.column_name) + N', 0) + ISNULL(SOURCE.' + QUOTENAME(c.column_name) + N', 0)')
										WHEN N'LEAST'    THEN N'LEAST(TARGET.' + QUOTENAME(c.column_name) + N', SOURCE.' + QUOTENAME(c.column_name) + N')'
										WHEN N'GREATEST' THEN N'GREATEST(TARGET.' + QUOTENAME(c.column_name) + N', SOURCE.' + QUOTENAME(c.column_name) + N')'
										ELSE N'SOURCE.' + QUOTENAME(c.column_name)
									  END AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY c.column_id)
						FROM	#TransferColumn AS c
						OUTER APPLY (SELECT TOP (1) l.expression FROM dbo.ufnTransferSplitList(@MergeList) AS l
									 WHERE l.is_valid = 1 AND l.column_name = c.column_name ORDER BY l.ordinal) AS mf
						WHERE	c.schema_name = @Schema AND c.table_name = @Table AND c.is_computed = 0 AND c.is_rowversion = 0
						AND		c.pk_ordinal IS NULL AND c.is_identity = 0;
					END
					ELSE	-- INSERT-BY-REFERRING: PK 로 MERGE, 겹치면 원본 값으로 갱신
						SELECT	@Upd = STRING_AGG(CAST(QUOTENAME(c.column_name) + N' = SOURCE.' + QUOTENAME(c.column_name) AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY c.column_id)
						FROM	#TransferColumn AS c
						WHERE	c.schema_name = @Schema AND c.table_name = @Table AND c.is_computed = 0 AND c.is_rowversion = 0
						AND		c.pk_ordinal IS NULL AND c.is_identity = 0;

					SET @Import = N'MERGE ' + @Obj + N' AS TARGET USING (' + @Source + N') AS SOURCE ON ' + @On
						+ N' WHEN NOT MATCHED THEN INSERT (' + @Cols + N') VALUES (' + @InsVals + N')'
						+ ISNULL(N' WHEN MATCHED THEN UPDATE SET ' + @Upd, N'')
						+ N'; SET @RowCount = @@ROWCOUNT;';
				END

				IF @HasIdentity = 1 AND @NewId = 0
					SET @Import =N'BEGIN TRY SET IDENTITY_INSERT ' + @Obj + N' ON; ' + @Import + N' SET IDENTITY_INSERT ' + @Obj + N' OFF; END TRY '
						+ N'BEGIN CATCH SET IDENTITY_INSERT ' + @Obj + N' OFF; THROW; END CATCH';
			END

			-- reffer (참조되는 테이블: 첫 PK 값을 모은다)
			IF @IsReffered = 1
				SET @Reffer = N'INSERT #TransferRefKey (table_name, key_value) SELECT DISTINCT N''' + REPLACE(@DataKey, N'''', N'''''') + N''', t.' + QUOTENAME(@Pk1)
					+ N' FROM ' + @Obj + N' AS t' + @Where
					+ N' AND NOT EXISTS (SELECT 1 FROM #TransferRefKey AS rk WHERE rk.table_name = N''' + REPLACE(@DataKey, N'''', N'''''')
					+ N''' AND rk.key_value = t.' + QUOTENAME(@Pk1) + N'); SET @RowCount = @@ROWCOUNT;';

			-- clean (원본 정리)
			IF @Type <> 'MERGE' OR UPPER(@InitList) = N'DELETE'
				SET @Clean = N'DELETE ' + @Obj + @Where + N'; SET @RowCount = @@ROWCOUNT;';
			ELSE IF @InitList IS NOT NULL
				SET @Clean = N'UPDATE ' + @Obj + N' SET '
					+ (SELECT STRING_AGG(CAST(QUOTENAME(column_name) + N' = ' + expression AS NVARCHAR(MAX)), N', ') WITHIN GROUP (ORDER BY ordinal)
					   FROM dbo.ufnTransferSplitList(@InitList) WHERE is_valid = 1)
					+ @Where + N'; SET @RowCount = @@ROWCOUNT;';

			IF @Clean IS NOT NULL
				SET @CleanCheck = N'SELECT @RowCount = COUNT(*) FROM ' + @Obj + @Where + N';';

			INSERT	#m (process_idx, schema_name, table_name, data_key, execute_type, key_column, reffer_table, process_level,
					query_export, query_reffer, query_import, query_import_check, query_clean, query_clean_check)
			VALUES	(@Idx, @Schema, @Table, @DataKey, @Type, @Key, @RefferKey, @PLevel,
					@Export, @Reffer, @Import, @ImportCheck, @Clean, @CleanCheck);
		END

		-- 3) 빈 범위로 실행해서 검증
		CREATE TABLE #TransferKey (key_value BIGINT NOT NULL PRIMARY KEY);
		CREATE TABLE #TransferRefKey (table_name NVARCHAR(300) COLLATE DATABASE_DEFAULT NOT NULL, key_value BIGINT NOT NULL, PRIMARY KEY (table_name, key_value));
		CREATE TABLE #err (process_idx INT, query_name VARCHAR(30) COLLATE DATABASE_DEFAULT, error_number INT, error_message NVARCHAR(2048) COLLATE DATABASE_DEFAULT);

		DECLARE	@Exec NVARCHAR(400) = QUOTENAME(@DatabaseName) + N'.sys.sp_executesql',
				@Params NVARCHAR(400) = N'@OwnerKey BIGINT, @NewOwnerKey BIGINT, @Options NVARCHAR(4000), @JsonData NVARCHAR(MAX), @JsonOut NVARCHAR(MAX) OUTPUT, @RowCount INT OUTPUT',
				@Q NVARCHAR(MAX), @QName VARCHAR(30), @Out NVARCHAR(MAX), @Cnt INT, @EmptyJson NVARCHAR(MAX) = N'[]';

		DECLARE q CURSOR LOCAL FAST_FORWARD FOR
			SELECT m.process_idx, v.query_name, v.query
			FROM #m AS m
			CROSS APPLY (VALUES ('query_export', m.query_export), ('query_reffer', m.query_reffer), ('query_import_check', m.query_import_check),
								('query_import', m.query_import), ('query_clean_check', m.query_clean_check), ('query_clean', m.query_clean)) AS v(query_name, query)
			WHERE v.query IS NOT NULL
			ORDER BY m.process_idx;
		OPEN q;
		FETCH NEXT FROM q INTO @Idx, @QName, @Q;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			BEGIN TRY
				BEGIN TRANSACTION;
				EXEC @Exec @Q, @Params, NULL, NULL, NULL, @EmptyJson, @Out OUTPUT, @Cnt OUTPUT;
				ROLLBACK TRANSACTION;
			END TRY
			BEGIN CATCH
				IF XACT_STATE() <> 0
					ROLLBACK TRANSACTION;
				INSERT #err VALUES (@Idx, @QName, ERROR_NUMBER(), ERROR_MESSAGE());
			END CATCH
			FETCH NEXT FROM q INTO @Idx, @QName, @Q;
		END
		CLOSE q;
		DEALLOCATE q;

		IF EXISTS (SELECT 1 FROM #err)
		BEGIN
			SELECT	rule_set = @RuleSet, database_name = @DatabaseName, issue_type = 'BUILD_ERROR',
					m.schema_name, m.table_name, m.execute_type, e.query_name, e.error_number, e.error_message,
					query = CASE e.query_name WHEN 'query_export' THEN m.query_export WHEN 'query_reffer' THEN m.query_reffer
								WHEN 'query_import_check' THEN m.query_import_check WHEN 'query_import' THEN m.query_import
								WHEN 'query_clean_check' THEN m.query_clean_check ELSE m.query_clean END
			FROM	#err AS e
			JOIN	#m AS m ON m.process_idx = e.process_idx
			ORDER BY e.process_idx, e.query_name;

			SET @IssueCount = (SELECT COUNT(*) FROM #err);
			PRINT CONCAT(N'만든 쿼리 중 ', @IssueCount, N'개가 실행되지 않아 저장하지 않았습니다. 결과셋을 확인하세요.');
			RETURN @ERROR_BUILD_FAILED;
		END

		IF @Debug = 1
		BEGIN
			SELECT rule_set = @RuleSet, database_name = @DatabaseName, * FROM #m ORDER BY process_idx;
			RETURN @ERROR_SQL_SUCCESS;
		END

		-- 4) 저장
		BEGIN TRANSACTION;

		DELETE dbo.TransferMetaData WHERE rule_set = @RuleSet;

		INSERT	dbo.TransferMetaData (rule_set, process_idx, database_name, schema_name, table_name, data_key, execute_type, key_column,
				reffer_table, process_level, query_export, query_reffer, query_import, query_import_check, query_clean, query_clean_check)
		SELECT	@RuleSet, process_idx, @DatabaseName, schema_name, table_name, data_key, execute_type, key_column,
				reffer_table, process_level, query_export, query_reffer, query_import, query_import_check, query_clean, query_clean_check
		FROM	#m;

		COMMIT TRANSACTION;

		SELECT	rule_set = @RuleSet, database_name = @DatabaseName,
				tables = COUNT(*),
				export_queries = COUNT(query_export), reffer_queries = COUNT(query_reffer),
				import_queries = COUNT(query_import), clean_queries = COUNT(query_clean),
				max_level = MAX(process_level)
		FROM	#m;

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

		IF @Table IS NOT NULL
			SET @ERROR_MESSAGE = N'[' + @Table + N'] ' + @ERROR_MESSAGE;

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
EXEC dbo.uspTransferBuildMetaData N'CHARACTER', N'GameDB', @Debug = 1		-- 만든 쿼리 확인 (저장 안 함)
EXEC dbo.uspTransferBuildMetaData N'CHARACTER', N'GameDB'
*/
