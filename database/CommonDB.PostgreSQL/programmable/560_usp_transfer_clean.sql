-- [Transfer] 이전 후 원본 정리 (옮긴 데이터 삭제 / MERGE 테이블 초기화)   (SQL Server: dbo.uspTransferClean)
--   참조되는 테이블의 키를 모두 모은 다음 process_idx 의 역순(참조하는 쪽부터)으로 지운다 — 외래 키가 있어도 지워진다.
--     INSERT-BY-* / DELETE : DELETE,  MERGE : init_list 대로 (NULL = 그대로, DELETE, UPDATE)
--   p_keys / p_owner_key / p_options 는 usp_transfer_export 에 준 값과 같아야 한다.
--   전체가 한 트랜잭션이다. p_debug = true 면 지울(바꿀) 행 수만 보여주고 쓰지 않는다.
--   오류: CF002 잘못된 인자, CF003 쿼리 없음
CREATE OR REPLACE FUNCTION usp_transfer_clean(
  p_rule_set   text,
  p_owner_key  bigint  DEFAULT NULL,
  p_keys       text    DEFAULT NULL,
  p_options    json    DEFAULT NULL,
  p_debug      boolean DEFAULT false
)
RETURNS TABLE (mode text, process_idx integer, data_key text, execute_type text, action text, reffer_keys bigint, affected_rows bigint)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  m       record;
  v_refs  jsonb := '{}';
  v_rows  bigint;
BEGIN
  IF NOT EXISTS (SELECT 1 FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set) THEN
    RAISE EXCEPTION '만들어진 이전 쿼리가 없습니다. usp_transfer_build_meta_data 를 먼저 실행하세요: %', p_rule_set USING ERRCODE = 'CF003';
  ELSIF p_owner_key IS NULL AND btrim(coalesce(p_keys, '')) = '' THEN
    RAISE EXCEPTION 'p_owner_key 나 p_keys 중 하나는 필요합니다.' USING ERRCODE = 'CF002';
  END IF;

  PERFORM usp_transfer_load_keys(p_keys);

  FOR m IN SELECT * FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND t.query_reffer IS NOT NULL ORDER BY t.process_idx LOOP
    EXECUTE m.query_reffer USING p_owner_key, NULL::bigint, p_options, NULL::json;
    GET DIAGNOSTICS v_rows = ROW_COUNT;
    v_refs := v_refs || jsonb_build_object(m.process_idx::text, v_rows);
  END LOOP;

  FOR m IN SELECT * FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND (t.query_clean IS NOT NULL OR t.query_reffer IS NOT NULL) ORDER BY t.process_idx DESC LOOP
    v_rows := NULL;
    BEGIN
      IF m.query_clean IS NOT NULL AND p_debug THEN
        EXECUTE m.query_clean_check INTO v_rows USING p_owner_key, NULL::bigint, p_options, NULL::json;
      ELSIF m.query_clean IS NOT NULL THEN
        EXECUTE m.query_clean USING p_owner_key, NULL::bigint, p_options, NULL::json;
        GET DIAGNOSTICS v_rows = ROW_COUNT;
      END IF;
    EXCEPTION WHEN OTHERS THEN
      RAISE EXCEPTION '[%] %', m.data_key, SQLERRM USING ERRCODE = SQLSTATE;
    END;

    RETURN QUERY SELECT CASE WHEN p_debug THEN 'CHECK' ELSE 'CLEAN' END, m.process_idx, m.data_key::text, m.execute_type::text,
                        split_part(m.query_clean, ' ', 1), (v_refs ->> m.process_idx::text)::bigint, v_rows;
  END LOOP;
END;
$$;