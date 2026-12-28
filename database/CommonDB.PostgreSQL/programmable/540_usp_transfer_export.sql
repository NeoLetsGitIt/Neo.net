-- [Transfer] 이전 데이터 내보내기 (원본 DB → JSON)   (SQL Server: dbo.uspTransferExport)
--   transfer_meta_data 의 query_export 를 process_idx 순서로 실행한다 (참조되는 테이블의 키를 먼저 모은다).
--   p_keys      : INSERT-BY-KEY / DELETE 규칙의 키 목록. JSON 배열 '[1,2]' 또는 쉼표 목록 '1,2'
--   p_owner_key : INSERT-BY-OWNER / MERGE 규칙의 키
--   p_options   : 규칙 조건에서 @Options 로 쓰는 JSON 객체
--   테이블(data_key)마다 한 행 (행이 없는 테이블은 빠진다). p_save = true 면 transfer_data 에 p_transfer_no 로 저장하고 json_data 는 NULL 로 돌려준다.
--   문서 하나로 받기: SELECT json_object_agg(data_key, json_data) FROM usp_transfer_export('COPY', p_keys => '5001', p_save => false);
--   p_debug = true 면 규칙별 결과를 보여주고 저장하지 않는다.
--   오류: CF002 잘못된 인자, CF003 쿼리 없음(usp_transfer_build_meta_data 필요), CF004 이미 저장된 transfer_no
CREATE OR REPLACE FUNCTION usp_transfer_export(
  p_rule_set     text,
  p_owner_key    bigint  DEFAULT NULL,
  p_keys         text    DEFAULT NULL,
  p_options      json    DEFAULT NULL,
  p_transfer_no  bigint  DEFAULT NULL,
  p_save         boolean DEFAULT true,
  p_overwrite    boolean DEFAULT false,
  p_debug        boolean DEFAULT false
)
RETURNS TABLE (transfer_no bigint, process_idx integer, data_key text, execute_type text, row_count integer, reffer_keys bigint, json_data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  m       record;
  v_save  boolean := p_save AND NOT p_debug;
  v_json  json;
  v_ref   bigint;
BEGIN
  IF NOT EXISTS (SELECT 1 FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set) THEN
    RAISE EXCEPTION '만들어진 이전 쿼리가 없습니다. usp_transfer_build_meta_data 를 먼저 실행하세요: %', p_rule_set USING ERRCODE = 'CF003';
  ELSIF p_owner_key IS NULL AND btrim(coalesce(p_keys, '')) = '' THEN
    RAISE EXCEPTION 'p_owner_key 나 p_keys 중 하나는 필요합니다.' USING ERRCODE = 'CF002';
  ELSIF v_save AND p_transfer_no IS NULL THEN
    RAISE EXCEPTION 'p_save = true 면 p_transfer_no 가 필요합니다.' USING ERRCODE = 'CF002';
  ELSIF v_save AND NOT p_overwrite AND EXISTS (SELECT 1 FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no) THEN
    RAISE EXCEPTION '이미 저장된 이전 데이터가 있습니다 (p_overwrite = true 로 교체): transfer_no %', p_transfer_no USING ERRCODE = 'CF004';
  END IF;

  PERFORM usp_transfer_load_keys(p_keys);
  CREATE TEMP TABLE IF NOT EXISTS tmp_transfer_out (process_idx integer, data_key text, execute_type text, row_count integer, reffer_keys bigint, json_data json) ON COMMIT DELETE ROWS;
  DELETE FROM tmp_transfer_out;

  FOR m IN SELECT * FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND (t.query_export IS NOT NULL OR t.query_reffer IS NOT NULL) ORDER BY t.process_idx LOOP
    v_json := NULL; v_ref := NULL;
    BEGIN
      IF m.query_export IS NOT NULL THEN
        EXECUTE m.query_export INTO v_json USING p_owner_key, NULL::bigint, p_options, NULL::json;
      END IF;
      IF m.query_reffer IS NOT NULL THEN
        EXECUTE m.query_reffer USING p_owner_key, NULL::bigint, p_options, NULL::json;
        GET DIAGNOSTICS v_ref = ROW_COUNT;
      END IF;
    EXCEPTION WHEN OTHERS THEN
      RAISE EXCEPTION '[%] %', m.data_key, SQLERRM USING ERRCODE = SQLSTATE;
    END;
    INSERT INTO tmp_transfer_out VALUES (m.process_idx, m.data_key, m.execute_type, coalesce(json_array_length(v_json), 0), v_ref, v_json);
  END LOOP;

  IF p_debug THEN
    RETURN QUERY SELECT NULL::bigint, o.* FROM tmp_transfer_out AS o ORDER BY o.process_idx;
    RETURN;
  END IF;

  IF v_save THEN
    DELETE FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no;
    INSERT INTO transfer_data (transfer_no, seq_no, rule_set, data_key, row_count, json_data)
    SELECT p_transfer_no, row_number() OVER (ORDER BY a.seq), p_rule_set, a.data_key, a.row_count, a.json_data
    FROM  (SELECT o.data_key, min(o.process_idx) AS seq, sum(o.row_count) AS row_count,
                  '[' || string_agg(substr(btrim(o.json_data::text), 2, length(btrim(o.json_data::text)) - 2), ',' ORDER BY o.process_idx) || ']' AS json_data
           FROM   tmp_transfer_out AS o WHERE o.json_data IS NOT NULL GROUP BY o.data_key) AS a;
  END IF;

  RETURN QUERY
  SELECT CASE WHEN v_save THEN p_transfer_no END, min(o.process_idx), o.data_key, min(o.execute_type), sum(o.row_count)::integer, sum(o.reffer_keys)::bigint,
         CASE WHEN NOT v_save THEN ('[' || string_agg(substr(btrim(o.json_data::text), 2, length(btrim(o.json_data::text)) - 2), ',' ORDER BY o.process_idx) || ']')::json END
  FROM   tmp_transfer_out AS o WHERE o.json_data IS NOT NULL
  GROUP  BY o.data_key
  ORDER  BY 2;
END;
$$;