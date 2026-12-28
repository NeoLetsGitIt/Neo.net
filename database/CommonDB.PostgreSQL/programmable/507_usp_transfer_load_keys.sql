-- [Transfer] 키 목록을 임시 테이블 tmp_transfer_key 로 읽고 tmp_transfer_ref_key 를 비운다 (export · clean · build 공통)
--   p_keys : JSON 배열 '[1,2]' 또는 쉼표 목록 '1,2'.   오류: CF002 정수 목록이 아님
CREATE OR REPLACE FUNCTION usp_transfer_load_keys(p_keys text)
RETURNS bigint
LANGUAGE plpgsql
AS $$
DECLARE
  v_items  text[];
  v_count  bigint;
BEGIN
  CREATE TEMP TABLE IF NOT EXISTS tmp_transfer_key (key_value bigint PRIMARY KEY) ON COMMIT DELETE ROWS;
  CREATE TEMP TABLE IF NOT EXISTS tmp_transfer_ref_key (table_name text, key_value bigint, PRIMARY KEY (table_name, key_value)) ON COMMIT DELETE ROWS;
  DELETE FROM tmp_transfer_key;
  DELETE FROM tmp_transfer_ref_key;

  IF btrim(coalesce(p_keys, '')) = '' THEN
    RETURN 0;
  END IF;

  IF p_keys IS JSON ARRAY THEN
    SELECT array_agg(btrim(j.v)) INTO v_items FROM json_array_elements_text(p_keys::json) AS j(v);
  ELSE
    SELECT array_agg(btrim(s.v)) INTO v_items FROM unnest(string_to_array(p_keys, ',')) AS s(v) WHERE btrim(s.v) <> '';
  END IF;

  IF v_items IS NULL OR EXISTS (SELECT 1 FROM unnest(v_items) AS i(v) WHERE NOT coalesce(pg_input_is_valid(i.v, 'bigint'), false)) THEN
    RAISE EXCEPTION 'p_keys 는 정수 목록이어야 합니다 (JSON 배열 또는 쉼표 목록): %', left(p_keys, 200) USING ERRCODE = 'CF002';
  END IF;

  INSERT INTO tmp_transfer_key SELECT DISTINCT i.v::bigint FROM unnest(v_items) AS i(v);
  GET DIAGNOSTICS v_count = ROW_COUNT;
  RETURN v_count;
END;
$$;