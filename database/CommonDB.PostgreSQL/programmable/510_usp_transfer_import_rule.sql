-- [Transfer] 이전 규칙 등록 (XML)   (SQL Server: dbo.uspTransferImportRule — 요소와 속성이 같다)
--   분류 요소 아래의 <TABLE .../> 를 읽는다. 분류 요소의 위치(중첩)는 상관없다.
--     <RULES>
--       <INSERT-BY-KEY>       <TABLE name="character" key="dbid" replace="nickname:'@T' || dbid;guild_id:0" /> </INSERT-BY-KEY>
--       <INSERT-BY-OWNER>     <TABLE name="account_item" key="account_id" /> </INSERT-BY-OWNER>
--       <INSERT-BY-REFERRING> <TABLE name="item_option" key="item_id" reffer="item" /> </INSERT-BY-REFERRING>
--       <MERGE>               <TABLE name="wallet" key="account_id" merge="gold:SUM" init="gold:0" /> </MERGE>
--       <DELETE>              <TABLE name="character_cache" key="char_id" /> </DELETE>
--       <EXCLUDE>             <TABLE name="server_info" /> </EXCLUDE>
--     </RULES>
--   예전 이름도 받는다: INSERT-BY-CHARACTER → INSERT-BY-KEY, INSERT-BY-ACCOUNT → INSERT-BY-OWNER, EXCEPTION / NOT-FOR-TRANSFER / TRANSFER-GUILD → EXCLUDE
--   TABLE 속성: name(필수) schema(기본 public) key and replace merge merge_on init reffer owner description
--   식 안의 @OwnerKey @NewOwnerKey @Options(json) 는 쿼리를 만들 때 인자로 바뀐다. 예: and="@Options ->> 'MoveSkin' = '1'"
--   p_replace = true 면 rule_set 을 통째로 교체, false 면 같은 (schema, table, 분류, key) 만 갱신하고 나머지는 추가.
--   규칙이 바뀌면 usp_transfer_build_meta_data 로 쿼리를 다시 만들어야 한다.   오류: CF002 잘못된 인자 / XML
CREATE OR REPLACE FUNCTION usp_transfer_import_rule(
  p_rule_set  text,
  p_rule_xml  xml,
  p_replace   boolean DEFAULT true
)
RETURNS TABLE (rule_set text, deleted_rules bigint, updated_rules bigint, inserted_rules bigint, total_rules bigint)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_rule_set  text := btrim(p_rule_set);
  v_bad       text;
  v_deleted   bigint := 0;
  v_updated   bigint;
  v_inserted  bigint;
BEGIN
  IF coalesce(v_rule_set, '') = '' OR p_rule_xml IS NULL THEN
    RAISE EXCEPTION 'p_rule_set 과 p_rule_xml 이 필요합니다.' USING ERRCODE = 'CF002';
  END IF;

  CREATE TEMP TABLE IF NOT EXISTS tmp_transfer_xml (
    category text, execute_type text, schema_name text, table_name text, key_column text, where_and text, replace_list text,
    merge_list text, merge_on text, init_list text, reffer_to text, owner_column text, description text
  ) ON COMMIT DELETE ROWS;
  DELETE FROM tmp_transfer_xml;

  -- 1) XML → 규칙 행
  INSERT INTO tmp_transfer_xml
  SELECT x.category,
         CASE upper(x.category)
           WHEN 'INSERT-BY-KEY' THEN 'INSERT-BY-KEY'      WHEN 'INSERT-BY-CHARACTER' THEN 'INSERT-BY-KEY'
           WHEN 'INSERT-BY-OWNER' THEN 'INSERT-BY-OWNER'  WHEN 'INSERT-BY-ACCOUNT' THEN 'INSERT-BY-OWNER'
           WHEN 'INSERT-BY-REFERRING' THEN 'INSERT-BY-REFERRING'
           WHEN 'MERGE' THEN 'MERGE'                      WHEN 'DELETE' THEN 'DELETE'
           WHEN 'EXCLUDE' THEN 'EXCLUDE'                  WHEN 'EXCEPTION' THEN 'EXCLUDE'
           WHEN 'NOT-FOR-TRANSFER' THEN 'EXCLUDE'         WHEN 'TRANSFER-GUILD' THEN 'EXCLUDE'
         END,
         coalesce(nullif(btrim(x.a_schema), ''), 'public'), nullif(btrim(x.a_name), ''), nullif(btrim(x.a_key), ''), nullif(btrim(x.a_and), ''),
         nullif(btrim(x.a_replace), ''), nullif(btrim(x.a_merge), ''), nullif(btrim(x.a_merge_on), ''), nullif(btrim(x.a_init), ''),
         nullif(btrim(x.a_reffer), ''), nullif(btrim(x.a_owner), ''), nullif(btrim(x.a_description), '')
  FROM   XMLTABLE('//TABLE' PASSING p_rule_xml COLUMNS
           category text PATH 'local-name(..)', a_schema text PATH '@schema', a_name text PATH '@name', a_key text PATH '@key', a_and text PATH '@and',
           a_replace text PATH '@replace', a_merge text PATH '@merge', a_merge_on text PATH '@merge_on', a_init text PATH '@init',
           a_reffer text PATH '@reffer', a_owner text PATH '@owner', a_description text PATH '@description') AS x;

  -- 2) 검증
  IF NOT EXISTS (SELECT 1 FROM tmp_transfer_xml) THEN
    RAISE EXCEPTION '<TABLE> 요소가 없습니다.' USING ERRCODE = 'CF002';
  END IF;

  SELECT string_agg(DISTINCT x.category, ', ') INTO v_bad FROM tmp_transfer_xml AS x WHERE x.execute_type IS NULL;
  IF v_bad IS NOT NULL THEN
    RAISE EXCEPTION '알 수 없는 분류 요소입니다: %', v_bad USING ERRCODE = 'CF002';
  END IF;

  SELECT string_agg(x.execute_type || ':' || coalesce(x.table_name, '(name 없음)'), ', ') INTO v_bad
  FROM   tmp_transfer_xml AS x
  WHERE  x.table_name IS NULL OR (x.execute_type <> 'EXCLUDE' AND x.key_column IS NULL) OR (x.execute_type = 'INSERT-BY-REFERRING' AND x.reffer_to IS NULL);
  IF v_bad IS NOT NULL THEN
    RAISE EXCEPTION '필수 속성이 없습니다 (name / EXCLUDE 외에는 key / INSERT-BY-REFERRING 은 reffer): %', v_bad USING ERRCODE = 'CF002';
  END IF;

  SELECT string_agg(d.name, ', ') INTO v_bad
  FROM  (SELECT format('%s:%s.%s(%s)', x.execute_type, x.schema_name, x.table_name, x.key_column) AS name FROM tmp_transfer_xml AS x GROUP BY 1 HAVING count(*) > 1) AS d;
  IF v_bad IS NOT NULL THEN
    RAISE EXCEPTION '같은 규칙이 두 번 있습니다: %', v_bad USING ERRCODE = 'CF002';
  END IF;

  -- 3) 저장
  IF p_replace THEN
    DELETE FROM transfer_rule AS r WHERE r.rule_set = v_rule_set;
    GET DIAGNOSTICS v_deleted = ROW_COUNT;
  END IF;

  UPDATE transfer_rule AS r
  SET    where_and = x.where_and, replace_list = x.replace_list, merge_list = x.merge_list, merge_on = x.merge_on, init_list = x.init_list,
         reffer_to = x.reffer_to, owner_column = x.owner_column, description = x.description, updated = now(), updated_by = session_user
  FROM   tmp_transfer_xml AS x
  WHERE  r.rule_set = v_rule_set AND r.schema_name = x.schema_name AND r.table_name = x.table_name
  AND    r.execute_type = x.execute_type AND r.key_column IS NOT DISTINCT FROM x.key_column;
  GET DIAGNOSTICS v_updated = ROW_COUNT;

  INSERT INTO transfer_rule (rule_set, schema_name, table_name, execute_type, key_column, where_and, replace_list, merge_list, merge_on, init_list, reffer_to, owner_column, description)
  SELECT v_rule_set, x.schema_name, x.table_name, x.execute_type, x.key_column, x.where_and, x.replace_list, x.merge_list, x.merge_on, x.init_list, x.reffer_to, x.owner_column, x.description
  FROM   tmp_transfer_xml AS x
  WHERE  NOT EXISTS (SELECT 1 FROM transfer_rule AS r
                     WHERE r.rule_set = v_rule_set AND r.schema_name = x.schema_name AND r.table_name = x.table_name
                     AND   r.execute_type = x.execute_type AND r.key_column IS NOT DISTINCT FROM x.key_column);
  GET DIAGNOSTICS v_inserted = ROW_COUNT;

  RETURN QUERY SELECT v_rule_set, v_deleted, v_updated, v_inserted, (SELECT count(*) FROM transfer_rule AS r WHERE r.rule_set = v_rule_set);
END;
$$;