-- [Transfer] 규칙과 테이블 정보를 임시 테이블로 읽는다 (usp_transfer_check_rule · usp_transfer_build_meta_data 공통)
--   tmp_transfer_column : 이 DB 의 컬럼,  tmp_transfer_rule : 규칙 + 참조 단계(lvl. NULL = 대상이 없거나 순환)
CREATE OR REPLACE FUNCTION usp_transfer_load_rule(p_rule_set text)
RETURNS void
LANGUAGE plpgsql
AS $$
DECLARE
  v_lvl  integer := 0;
BEGIN
  IF NOT EXISTS (SELECT 1 FROM transfer_rule AS r WHERE r.rule_set = p_rule_set) THEN
    RAISE EXCEPTION '등록된 규칙이 없습니다: %', p_rule_set USING ERRCODE = 'CF003';
  END IF;

  CREATE TEMP TABLE IF NOT EXISTS tmp_transfer_column (
    schema_name text, table_name text, column_id integer, column_name text, type_name text, type_text text,
    is_nullable boolean, is_identity boolean, is_computed boolean, is_supported boolean, pk_ordinal integer
  ) ON COMMIT DELETE ROWS;
  CREATE TEMP TABLE IF NOT EXISTS tmp_transfer_rule (
    rule_id integer PRIMARY KEY, schema_name text, table_name text, data_key text, execute_type text, key_column text, where_and text,
    replace_list text, merge_list text, merge_on text, init_list text, reffer_to text, owner_column text, has_table boolean, lvl integer, reffer_rule_id integer
  ) ON COMMIT DELETE ROWS;
  DELETE FROM tmp_transfer_column;
  DELETE FROM tmp_transfer_rule;

  INSERT INTO tmp_transfer_column SELECT * FROM usp_transfer_table_schema();

  INSERT INTO tmp_transfer_rule
  SELECT r.rule_id, r.schema_name, r.table_name, CASE WHEN r.schema_name = 'public' THEN r.table_name ELSE r.schema_name || '.' || r.table_name END,
         r.execute_type, r.key_column, r.where_and, r.replace_list, r.merge_list, r.merge_on, r.init_list, r.reffer_to,
         coalesce(r.owner_column, CASE WHEN r.execute_type IN ('INSERT-BY-OWNER', 'MERGE') THEN r.key_column END),
         EXISTS (SELECT 1 FROM tmp_transfer_column AS c WHERE c.schema_name = r.schema_name AND c.table_name = r.table_name),
         CASE WHEN r.execute_type <> 'INSERT-BY-REFERRING' THEN 0 END
  FROM   transfer_rule AS r
  WHERE  r.rule_set = p_rule_set;

  -- 참조 대상 (reffer 는 'table' 또는 'schema.table')
  UPDATE tmp_transfer_rule AS r
  SET    reffer_rule_id = (SELECT min(t.rule_id) FROM tmp_transfer_rule AS t
                           WHERE (t.table_name = r.reffer_to OR t.schema_name || '.' || t.table_name = r.reffer_to) AND t.execute_type <> 'EXCLUDE')
  WHERE  r.execute_type = 'INSERT-BY-REFERRING';

  -- 참조 단계: 대상 테이블의 규칙이 모두 매겨진 것부터
  LOOP
    v_lvl := v_lvl + 1;
    UPDATE tmp_transfer_rule AS r
    SET    lvl = v_lvl
    WHERE  r.lvl IS NULL AND r.reffer_rule_id IS NOT NULL
    AND    NOT EXISTS (SELECT 1 FROM tmp_transfer_rule AS g JOIN tmp_transfer_rule AS t ON t.data_key = g.data_key AND t.execute_type <> 'EXCLUDE'
                       WHERE g.rule_id = r.reffer_rule_id AND t.lvl IS NULL);
    EXIT WHEN NOT FOUND;
  END LOOP;
END;
$$;