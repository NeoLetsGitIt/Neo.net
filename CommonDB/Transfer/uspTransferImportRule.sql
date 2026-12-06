-- [Transfer] 이전 규칙 등록 (XML)
--   분류 요소 아래의 <TABLE .../> 를 읽는다. 분류 요소의 위치(중첩)는 상관없다.
--     <RULES>
--       <INSERT-BY-KEY>       <TABLE name="Character" key="dbid" replace="nickname:N'@T'+CAST(dbid AS NVARCHAR(20));guild_id:0" /> </INSERT-BY-KEY>
--       <INSERT-BY-OWNER>     <TABLE name="AccountItem" key="account_id" /> </INSERT-BY-OWNER>
--       <INSERT-BY-REFERRING> <TABLE name="ItemOption" key="item_id" reffer="Item" /> </INSERT-BY-REFERRING>
--       <MERGE>               <TABLE name="Wallet" key="account_id" merge="gold:SUM" init="gold:0" /> </MERGE>
--       <DELETE>              <TABLE name="CharacterCache" key="char_id" /> </DELETE>
--       <EXCLUDE>             <TABLE name="ServerInfo" /> </EXCLUDE>
--     </RULES>
--   예전 이름도 받는다: INSERT-BY-CHARACTER → INSERT-BY-KEY, INSERT-BY-ACCOUNT → INSERT-BY-OWNER,
--                       EXCEPTION / NOT-FOR-TRANSFER / TRANSFER-GUILD → EXCLUDE
--   TABLE 속성: name(필수) schema key and replace merge merge_on init reffer owner description
--   @Replace = 1 이면 rule_set 을 통째로 교체, 0 이면 같은 (schema, table, 분류, key) 만 갱신하고 나머지는 추가.
--   규칙이 바뀌면 uspTransferBuildMetaData 로 쿼리를 다시 만들어야 한다.
--   반환: 0 성공, 1 예외, 2 잘못된 인자/XML
CREATE PROCEDURE [dbo].[uspTransferImportRule]
	@RuleSet	NVARCHAR(100),
	@RuleXml	XML,
	@Replace	BIT		= 1
AS
BEGIN
	SET NOCOUNT, XACT_ABORT ON;

	--################################################
	DECLARE @INIT_TRANCOUNT			INT = @@TRANCOUNT,
	-- Declare Common Error Variable
			@ERROR_SQL_SUCCESS		INT = 0,
			@ERROR_SQL_EXCEPTION	INT = 1,
			@ERROR_INVALID_PARAM	INT = 2;
	--################################################

	DECLARE @Bad NVARCHAR(MAX);

	SET @RuleSet = LTRIM(RTRIM(@RuleSet));
	IF ISNULL(@RuleSet, N'') = N'' OR @RuleXml IS NULL
	BEGIN
		RAISERROR(N'@RuleSet 과 @RuleXml 이 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	-- 1) XML → 규칙 행
	SELECT	category		= x.t.value('local-name(..)', 'NVARCHAR(100)'),
			schema_name		= NULLIF(LTRIM(RTRIM(x.t.value('@schema', 'NVARCHAR(128)'))), N''),
			table_name		= NULLIF(LTRIM(RTRIM(x.t.value('@name', 'NVARCHAR(128)'))), N''),
			key_column		= NULLIF(LTRIM(RTRIM(x.t.value('@key', 'NVARCHAR(128)'))), N''),
			where_and		= NULLIF(LTRIM(RTRIM(x.t.value('@and', 'NVARCHAR(2000)'))), N''),
			replace_list	= NULLIF(LTRIM(RTRIM(x.t.value('@replace', 'NVARCHAR(2000)'))), N''),
			merge_list		= NULLIF(LTRIM(RTRIM(x.t.value('@merge', 'NVARCHAR(2000)'))), N''),
			merge_on		= NULLIF(LTRIM(RTRIM(x.t.value('@merge_on', 'NVARCHAR(2000)'))), N''),
			init_list		= NULLIF(LTRIM(RTRIM(x.t.value('@init', 'NVARCHAR(2000)'))), N''),
			reffer_to		= NULLIF(LTRIM(RTRIM(x.t.value('@reffer', 'NVARCHAR(128)'))), N''),
			owner_column	= NULLIF(LTRIM(RTRIM(x.t.value('@owner', 'NVARCHAR(128)'))), N''),
			description		= NULLIF(LTRIM(RTRIM(x.t.value('@description', 'NVARCHAR(500)'))), N'')
	INTO	#x
	FROM	@RuleXml.nodes('//TABLE') AS x(t);

	ALTER TABLE #x ADD execute_type VARCHAR(30) COLLATE DATABASE_DEFAULT NULL;

	UPDATE	#x
	SET		execute_type = CASE UPPER(category)
								WHEN N'INSERT-BY-KEY'		THEN 'INSERT-BY-KEY'
								WHEN N'INSERT-BY-CHARACTER'	THEN 'INSERT-BY-KEY'
								WHEN N'INSERT-BY-OWNER'		THEN 'INSERT-BY-OWNER'
								WHEN N'INSERT-BY-ACCOUNT'	THEN 'INSERT-BY-OWNER'
								WHEN N'INSERT-BY-REFERRING'	THEN 'INSERT-BY-REFERRING'
								WHEN N'MERGE'				THEN 'MERGE'
								WHEN N'DELETE'				THEN 'DELETE'
								WHEN N'EXCLUDE'				THEN 'EXCLUDE'
								WHEN N'EXCEPTION'			THEN 'EXCLUDE'
								WHEN N'NOT-FOR-TRANSFER'	THEN 'EXCLUDE'
								WHEN N'TRANSFER-GUILD'		THEN 'EXCLUDE'
							END,
			schema_name = ISNULL(schema_name, N'dbo');

	-- 2) 검증
	IF NOT EXISTS (SELECT 1 FROM #x)
	BEGIN
		RAISERROR(N'<TABLE> 요소가 없습니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	SELECT @Bad = STRING_AGG(CAST(category AS NVARCHAR(MAX)), N', ') FROM (SELECT DISTINCT category FROM #x WHERE execute_type IS NULL) AS d;
	IF @Bad IS NOT NULL
	BEGIN
		RAISERROR(N'알 수 없는 분류 요소입니다: %s', 16, 1, @Bad);
		RETURN @ERROR_INVALID_PARAM;
	END

	SELECT @Bad = STRING_AGG(CAST(CONCAT(execute_type, N':', ISNULL(table_name, N'(name 없음)')) AS NVARCHAR(MAX)), N', ')
	FROM	#x
	WHERE	table_name IS NULL
	OR		(execute_type <> 'EXCLUDE' AND key_column IS NULL)
	OR		(execute_type = 'INSERT-BY-REFERRING' AND reffer_to IS NULL);
	IF @Bad IS NOT NULL
	BEGIN
		RAISERROR(N'필수 속성이 없습니다 (name / EXCLUDE 외에는 key / INSERT-BY-REFERRING 은 reffer): %s', 16, 1, @Bad);
		RETURN @ERROR_INVALID_PARAM;
	END

	SELECT @Bad = STRING_AGG(CAST(CONCAT(execute_type, N':', schema_name, N'.', table_name, N'(', key_column, N')') AS NVARCHAR(MAX)), N', ')
	FROM	(SELECT execute_type, schema_name, table_name, key_column FROM #x
			 GROUP BY execute_type, schema_name, table_name, key_column HAVING COUNT(*) > 1) AS d;
	IF @Bad IS NOT NULL
	BEGIN
		RAISERROR(N'같은 규칙이 두 번 있습니다: %s', 16, 1, @Bad);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		DECLARE @Deleted INT = 0, @Updated INT = 0, @Inserted INT = 0;

		IF @INIT_TRANCOUNT = 0
			BEGIN TRANSACTION;

		IF @Replace = 1
		BEGIN
			DELETE dbo.TransferRule WHERE rule_set = @RuleSet;
			SET @Deleted = @@ROWCOUNT;
		END

		UPDATE	r
		SET		where_and = x.where_and, replace_list = x.replace_list, merge_list = x.merge_list, merge_on = x.merge_on,
				init_list = x.init_list, reffer_to = x.reffer_to, owner_column = x.owner_column, description = x.description,
				updated = SYSDATETIME(), updated_by = SUSER_SNAME()
		FROM	dbo.TransferRule AS r
		JOIN	#x AS x
				ON  r.rule_set = @RuleSet AND r.schema_name = x.schema_name AND r.table_name = x.table_name
				AND r.execute_type = x.execute_type AND EXISTS (SELECT r.key_column INTERSECT SELECT x.key_column);
		SET @Updated = @@ROWCOUNT;

		INSERT	dbo.TransferRule (rule_set, schema_name, table_name, execute_type, key_column, where_and, replace_list,
				merge_list, merge_on, init_list, reffer_to, owner_column, description)
		SELECT	@RuleSet, x.schema_name, x.table_name, x.execute_type, x.key_column, x.where_and, x.replace_list,
				x.merge_list, x.merge_on, x.init_list, x.reffer_to, x.owner_column, x.description
		FROM	#x AS x
		WHERE	NOT EXISTS (SELECT 1 FROM dbo.TransferRule AS r
							WHERE r.rule_set = @RuleSet AND r.schema_name = x.schema_name AND r.table_name = x.table_name
							AND r.execute_type = x.execute_type AND EXISTS (SELECT r.key_column INTERSECT SELECT x.key_column));
		SET @Inserted = @@ROWCOUNT;

		IF @INIT_TRANCOUNT = 0
			COMMIT TRANSACTION;

		SELECT	rule_set = @RuleSet, deleted_rules = @Deleted, updated_rules = @Updated, inserted_rules = @Inserted,
				total_rules = (SELECT COUNT(*) FROM dbo.TransferRule WHERE rule_set = @RuleSet);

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
EXEC dbo.uspTransferImportRule N'CHARACTER', N'<RULES>
  <INSERT-BY-KEY><TABLE name="Character" key="dbid" replace="guild_id:0" description="캐릭터" /></INSERT-BY-KEY>
  <EXCLUDE><TABLE name="ServerInfo" /></EXCLUDE>
</RULES>'
SELECT * FROM dbo.TransferRule WHERE rule_set = N'CHARACTER'
*/
