-- [Performance] usp_perf_* 공통: 섹션이 켜져 있으면 조회를 실행해 행마다 JSON 으로 돌려준다.
--   PostgreSQL 함수는 모양이 다른 결과셋을 여러 개 돌려줄 수 없어서 모든 usp_perf_* 는 (section, title, row_no, data json) 하나로 모은다.
--   표로 보려면:  SELECT x.* FROM usp_perf_cpu('D1') AS p, json_to_record(p.data) AS x(query text, calls bigint, exec_ms numeric);
--   결과가 없으면 row_no = 0 한 행. 확장이 없거나 권한이 없어 조회하지 못하면 data 에 note / error 를 담고 다음 섹션을 계속한다.
CREATE OR REPLACE FUNCTION ufn_perf_run(
  p_section    text,
  p_code       text,
  p_title      text,
  p_sql        text,
  p_extension  text   DEFAULT NULL,  -- 필요한 확장
  p_args       text[] DEFAULT NULL   -- 조회 안에서 ($1)[n] 으로 쓰는 값
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
DECLARE
  v_count  bigint;
BEGIN
  IF NOT ufn_perf_section_enabled(p_section, split_part(p_code, '-', 1)) AND NOT ufn_perf_section_enabled(p_section, p_code) THEN
    RETURN;
  END IF;

  IF p_extension IS NOT NULL AND NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = p_extension) THEN
    RETURN QUERY SELECT p_code, p_title, 0::bigint,
      json_build_object('note', format('%s 확장이 필요합니다 (CREATE EXTENSION %s)', p_extension, p_extension));
    RETURN;
  END IF;

  BEGIN
    RETURN QUERY EXECUTE format('SELECT %L::text, %L::text, row_number() OVER (), row_to_json(q) FROM (%s) AS q', p_code, p_title, p_sql) USING p_args;
    GET DIAGNOSTICS v_count = ROW_COUNT;
    IF v_count = 0 THEN
      RETURN QUERY SELECT p_code, p_title, 0::bigint, NULL::json;
    END IF;
  EXCEPTION WHEN OTHERS THEN
    RETURN QUERY SELECT p_code, p_title, 0::bigint, json_build_object('error', SQLERRM, 'sql_state', SQLSTATE);
  END;
END;
$$;