-- [Transfer] 이전 데이터 문서(JSON)를 transfer_data 에 저장   (SQL Server: dbo.uspTransferSaveData)
--   문서 형식: { "data_key": [ 행, ... ], ... }  (usp_transfer_get_data 가 만드는 형식). 저장한 뒤 usp_transfer_import(p_transfer_no) 로 가져온다.
--   이미 있는 transfer_no 는 p_overwrite = true 일 때만 교체한다.   오류: CF002 잘못된 인자, CF004 이미 저장된 transfer_no
CREATE OR REPLACE FUNCTION usp_transfer_save_data(
  p_transfer_no  bigint,
  p_json         json,
  p_rule_set     text    DEFAULT NULL,   -- 기록용
  p_overwrite    boolean DEFAULT false
)
RETURNS TABLE (transfer_no bigint, replaced_rows bigint, tables bigint, total_rows bigint)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_bad      text;
  v_deleted  bigint;
BEGIN
  IF p_transfer_no IS NULL OR coalesce(json_typeof(p_json), '') <> 'object' THEN
    RAISE EXCEPTION 'p_transfer_no 와 { "테이블": [행...] } 형식의 p_json 이 필요합니다.' USING ERRCODE = 'CF002';
  END IF;

  SELECT string_agg(left(e.key, 100), ', ') INTO v_bad FROM json_each(p_json) AS e WHERE json_typeof(e.value) <> 'array' OR length(e.key) > 300;
  IF v_bad IS NOT NULL THEN
    RAISE EXCEPTION '값이 행 배열이 아니거나 키가 300자를 넘습니다: %', v_bad USING ERRCODE = 'CF002';
  END IF;
  IF NOT p_overwrite AND EXISTS (SELECT 1 FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no) THEN
    RAISE EXCEPTION '이미 저장된 이전 데이터가 있습니다 (p_overwrite = true 로 교체): transfer_no %', p_transfer_no USING ERRCODE = 'CF004';
  END IF;

  DELETE FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no;
  GET DIAGNOSTICS v_deleted = ROW_COUNT;

  INSERT INTO transfer_data (transfer_no, seq_no, rule_set, data_key, row_count, json_data)
  SELECT p_transfer_no, e.no, p_rule_set, e.key, json_array_length(e.value), e.value::text FROM json_each(p_json) WITH ORDINALITY AS e(key, value, no);

  RETURN QUERY SELECT p_transfer_no, v_deleted, count(*), coalesce(sum(d.row_count), 0)::bigint FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no;
END;
$$;