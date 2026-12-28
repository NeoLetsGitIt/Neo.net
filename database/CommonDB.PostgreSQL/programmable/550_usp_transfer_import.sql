-- [Transfer] 이전 데이터 가져오기 (JSON → 이 DB)   (SQL Server: dbo.uspTransferImport)
--   데이터는 p_transfer_no (transfer_data) 또는 p_json 문서({ "data_key": [행...] }) 중 하나로 받는다.
--   테이블(data_key)마다 import 쿼리 하나를 골라 process_idx 순서로 실행한다 (규칙이 여럿이면 MERGE > INSERT-BY-REFERRING > INSERT-BY-KEY/OWNER).
--   p_new_owner_key : 규칙의 owner 컬럼(INSERT-BY-OWNER / MERGE 는 key 컬럼)을 이 값으로 바꿔 넣는다
--   전체가 한 트랜잭션이다. p_debug = true 면 JSON 을 읽어 보기만 하고(행 수 확인) 쓰지 않는다.
--   오류: CF002 잘못된 인자, CF003 쿼리 / 데이터 없음, CF004 규칙에 없는 테이블 (아무것도 하지 않음). 그 밖의 오류는 앞에 [transfer_no/테이블] 을 붙인다.
CREATE OR REPLACE FUNCTION usp_transfer_import(
  p_rule_set       text,
  p_transfer_no    bigint  DEFAULT NULL,
  p_json           json    DEFAULT NULL,
  p_new_owner_key  bigint  DEFAULT NULL,
  p_options        json    DEFAULT NULL,
  p_debug          boolean DEFAULT false
)
RETURNS TABLE (transfer_no bigint, mode text, data_key text, execute_type text, process_idx integer, json_rows integer, affected_rows bigint)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  j       record;
  s       record;
  v_bad   text;
  v_rows  bigint;
BEGIN
  IF NOT EXISTS (SELECT 1 FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set) THEN
    RAISE EXCEPTION '만들어진 이전 쿼리가 없습니다. usp_transfer_build_meta_data 를 먼저 실행하세요: %', p_rule_set USING ERRCODE = 'CF003';
  ELSIF (p_transfer_no IS NULL) = (p_json IS NULL) THEN
    RAISE EXCEPTION 'p_transfer_no 와 p_json 중 하나만 지정하세요.' USING ERRCODE = 'CF002';
  ELSIF json_typeof(p_json) <> 'object' THEN
    RAISE EXCEPTION 'p_json 은 { "테이블": [행...] } 형식의 JSON 객체여야 합니다.' USING ERRCODE = 'CF002';
  END IF;

  CREATE TEMP TABLE IF NOT EXISTS tmp_transfer_job (src_no bigint, data_key text, json_data json, json_rows integer, process_idx integer, schema_name text, table_name text, execute_type text, query text) ON COMMIT DELETE ROWS;
  DELETE FROM tmp_transfer_job;

  IF p_json IS NOT NULL THEN
    SELECT string_agg(e.key, ', ') INTO v_bad FROM json_each(p_json) AS e WHERE json_typeof(e.value) <> 'array';
    IF v_bad IS NOT NULL THEN
      RAISE EXCEPTION 'p_json 의 값은 행 배열이어야 합니다: %', v_bad USING ERRCODE = 'CF002';
    END IF;
  END IF;

  INSERT INTO tmp_transfer_job
  SELECT x.no, x.data_key, x.json_data, x.json_rows, m.process_idx, m.schema_name, m.table_name, m.execute_type, CASE WHEN p_debug THEN m.query_import_check ELSE m.query_import END
  FROM  (SELECT d.seq_no::bigint AS no, d.data_key::text AS data_key, d.json_data::json AS json_data, d.row_count AS json_rows FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no
         UNION ALL
         SELECT e.no, e.key, e.value, json_array_length(e.value) FROM json_each(p_json) WITH ORDINALITY AS e(key, value, no)) AS x
  LEFT   JOIN LATERAL (SELECT t.* FROM transfer_meta_data AS t
                       WHERE  t.rule_set = p_rule_set AND t.data_key = x.data_key AND t.query_import IS NOT NULL
                       ORDER  BY CASE t.execute_type WHEN 'MERGE' THEN 1 WHEN 'INSERT-BY-REFERRING' THEN 2 ELSE 3 END, t.process_idx LIMIT 1) AS m ON true;
  IF NOT FOUND THEN
    IF p_transfer_no IS NOT NULL THEN
      RAISE EXCEPTION '저장된 이전 데이터가 없습니다: transfer_no %', p_transfer_no USING ERRCODE = 'CF003';
    END IF;
    RETURN;   -- 빈 문서
  END IF;

  SELECT string_agg(t.data_key, ', ') INTO v_bad FROM tmp_transfer_job AS t WHERE t.query IS NULL;
  IF v_bad IS NOT NULL THEN
    RAISE EXCEPTION '규칙에 없거나 옮기지 않는 테이블의 데이터가 있어 가져오지 않았습니다: %', v_bad USING ERRCODE = 'CF004';
  END IF;

  FOR j IN SELECT * FROM tmp_transfer_job AS t ORDER BY t.process_idx, t.src_no LOOP
    BEGIN
      IF p_debug THEN
        EXECUTE j.query INTO v_rows USING NULL::bigint, p_new_owner_key, p_options, j.json_data;
      ELSE
        EXECUTE j.query USING NULL::bigint, p_new_owner_key, p_options, j.json_data;
        GET DIAGNOSTICS v_rows = ROW_COUNT;

        -- IDENTITY · serial 값을 그대로 넣었으면 다음 값이 겹치지 않게 시퀀스를 올린다
        IF strpos(j.query, 'OVERRIDING SYSTEM VALUE') > 0 THEN
          FOR s IN SELECT c.column_name, pg_get_serial_sequence(format('%I.%I', j.schema_name, j.table_name), c.column_name) AS seq
                   FROM usp_transfer_table_schema(j.schema_name, j.table_name) AS c WHERE c.is_identity
          LOOP
            IF s.seq IS NOT NULL THEN
              EXECUTE format('SELECT setval(%L, x.v) FROM (SELECT max(%I)::bigint AS v FROM %I.%I) AS x WHERE x.v > (SELECT last_value FROM %s)',
                             s.seq, s.column_name, j.schema_name, j.table_name, s.seq);
            END IF;
          END LOOP;
        END IF;
      END IF;
    EXCEPTION WHEN OTHERS THEN
      RAISE EXCEPTION '[%] %', concat_ws('/', p_transfer_no, j.data_key), SQLERRM USING ERRCODE = SQLSTATE;
    END;

    RETURN QUERY SELECT p_transfer_no, CASE WHEN p_debug THEN 'CHECK' ELSE 'IMPORT' END, j.data_key, j.execute_type, j.process_idx, j.json_rows, v_rows;
  END LOOP;
END;
$$;