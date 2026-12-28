-- [Performance] Query Store 자리 = pg_stat_statements   (SQL Server: dbo.uspPerfQueryStore)
--   필요: shared_preload_libraries = 'pg_stat_statements', CREATE EXTENSION pg_stat_statements.
--   누적 통계라 시간대별 이력이 없다 → SQL Server 판의 시간 인자와 [8] 시간대별 추이 · [9] 강제 플랜 · [12] 힌트는 없다. 이력이 필요하면 주기적으로 떠 둔다.
--   [1] 상태 / 설정 [2] 권장 설정 [3] 상위 소비 [4] 평균보다 크게 느려진 적이 있는 쿼리 [5] 사용자 · DB 마다 갈린 쿼리 [6] I/O 상위 [7] 문자열로 찾기 (p_object_name)
--   [10] 실행 계획 (p_query_id — 값 없이 만드는 일반 계획, 문장을 실행하지 않음) [11] 저장소를 많이 차지하는 사용자 [13] 관리 명령
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_query_store(
  p_section  text DEFAULT NULL,
  p_top_n  integer DEFAULT 20,   -- [3][4][6] 상위 N
  p_slowdown_x  numeric DEFAULT 2.0,   -- [4] 최대가 평균의 몇 배 이상
  p_min_avg_ms  numeric DEFAULT 50,   -- [4] 이보다 빠른 쿼리는 제외 (최대 시간 기준)
  p_min_execs  integer DEFAULT 10,   -- [4] 최소 실행 수
  p_object_name  text DEFAULT NULL,   -- [7] 문장에 이 이름이 들어간 것
  p_query_id  bigint DEFAULT NULL   -- [10] queryid
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_query  text;
  v_line   text;
  v_no     bigint := 0;
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '1', '상태 / 설정', $q$
SELECT name, setting FROM pg_settings WHERE name LIKE 'pg_stat_statements.%' OR name IN ('shared_preload_libraries', 'compute_query_id', 'track_io_timing', 'track_functions') ORDER BY name
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '2', '권장 설정 템플릿 (실행하지 않음)', $q$
SELECT * FROM (VALUES ('ALTER SYSTEM SET shared_preload_libraries = ''pg_stat_statements'';  -- 재시작 필요. 이미 있는 값은 쉼표로 이어 쓴다'), ('ALTER SYSTEM SET pg_stat_statements.track = ''all'';  -- 함수 안의 문장까지'),
              ('ALTER SYSTEM SET pg_stat_statements.max = 10000;'), ('ALTER SYSTEM SET track_io_timing = on;'), ('ALTER SYSTEM SET track_functions = ''pl'';'), ('SELECT pg_reload_conf();'), ('CREATE EXTENSION IF NOT EXISTS pg_stat_statements;')) AS v(script)
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '3', '상위 소비 (총 실행 시간 순)', $q$
SELECT s.queryid, d.datname, s.calls, round(s.total_exec_time::numeric, 1) AS total_ms, round(s.mean_exec_time::numeric, 3) AS avg_ms, s.rows, s.shared_blks_hit + s.shared_blks_read AS logical_blks, left(regexp_replace(s.query, '\s+', ' ', 'g'), 500) AS query FROM pg_stat_statements AS s JOIN pg_database AS d ON d.oid = s.dbid ORDER BY s.total_exec_time DESC LIMIT ($1)[1]::integer
$q$, 'pg_stat_statements', ARRAY[p_top_n::text, p_slowdown_x::text, p_min_avg_ms::text, p_min_execs::text, p_object_name, p_query_id::text]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '4', '평균보다 크게 느려진 적이 있는 쿼리', $q$
SELECT queryid, calls, round(mean_exec_time::numeric, 3) AS avg_ms, round(max_exec_time::numeric, 1) AS max_ms, round((max_exec_time / nullif(mean_exec_time, 0))::numeric, 1) AS slowdown_x, left(regexp_replace(query, '\s+', ' ', 'g'), 500) AS query FROM pg_stat_statements WHERE calls >= ($1)[4]::integer AND max_exec_time >= ($1)[3]::numeric AND max_exec_time >= ($1)[2]::numeric * mean_exec_time ORDER BY max_exec_time DESC LIMIT ($1)[1]::integer
$q$, 'pg_stat_statements', ARRAY[p_top_n::text, p_slowdown_x::text, p_min_avg_ms::text, p_min_execs::text, p_object_name, p_query_id::text]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '5', '사용자 · DB 마다 갈린 쿼리', $q$
SELECT queryid, count(*) AS entries, round(min(mean_exec_time)::numeric, 3) AS min_avg_ms, round(max(mean_exec_time)::numeric, 3) AS max_avg_ms, left(regexp_replace(min(query), '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements GROUP BY queryid HAVING count(*) > 1 ORDER BY max(mean_exec_time) - min(mean_exec_time) DESC LIMIT ($1)[1]::integer
$q$, 'pg_stat_statements', ARRAY[p_top_n::text, p_slowdown_x::text, p_min_avg_ms::text, p_min_execs::text, p_object_name, p_query_id::text]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '6', 'I/O 상위 (디스크 읽기 + 임시 파일)', $q$
SELECT queryid, calls, shared_blks_read, temp_blks_read + temp_blks_written AS temp_blks, round(mean_exec_time::numeric, 3) AS avg_ms, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements ORDER BY shared_blks_read + temp_blks_read + temp_blks_written DESC LIMIT ($1)[1]::integer
$q$, 'pg_stat_statements', ARRAY[p_top_n::text, p_slowdown_x::text, p_min_avg_ms::text, p_min_execs::text, p_object_name, p_query_id::text]);
  IF p_object_name IS NOT NULL THEN
    RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '7', '문자열로 찾기', $q$
SELECT queryid, toplevel, calls, round(total_exec_time::numeric, 1) AS total_ms, round(mean_exec_time::numeric, 3) AS avg_ms, left(regexp_replace(query, '\s+', ' ', 'g'), 500) AS query FROM pg_stat_statements WHERE strpos(lower(query), lower(($1)[5])) > 0 ORDER BY total_exec_time DESC LIMIT 50
$q$, 'pg_stat_statements', ARRAY[p_top_n::text, p_slowdown_x::text, p_min_avg_ms::text, p_min_execs::text, p_object_name, p_query_id::text]);
  END IF;
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '11', '저장소를 많이 차지하는 사용자 · DB', $q$
SELECT r.rolname, d.datname, count(*) AS entries, count(*) FILTER (WHERE s.calls = 1) AS single_use, pg_size_pretty(sum(length(s.query))::bigint) AS text_size FROM pg_stat_statements AS s LEFT JOIN pg_roles AS r ON r.oid = s.userid LEFT JOIN pg_database AS d ON d.oid = s.dbid GROUP BY 1, 2 ORDER BY 3 DESC
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '13', '관리 명령 템플릿 (실행하지 않음)', $q$
SELECT * FROM (VALUES ('SELECT pg_stat_statements_reset();  -- 전부 초기화'), ('SELECT pg_stat_statements_reset(0, 0, <queryid>);  -- 문장 하나만'), ('SELECT * FROM usp_maint_query_store();  -- 오래된 일회성 쿼리 정리')) AS v(script)
$q$);

  -- [10] 일반 계획 (GENERIC_PLAN, 16+). ANALYZE 가 아니므로 문장은 실행되지 않는다
  IF p_query_id IS NOT NULL AND (p_section IS NULL OR ufn_perf_section_enabled(p_section, '10')) THEN
    BEGIN
      SELECT s.query INTO v_query FROM pg_stat_statements AS s
      WHERE  s.queryid = p_query_id AND s.dbid = (SELECT d.oid FROM pg_database AS d WHERE d.datname = current_database()) LIMIT 1;
      IF v_query IS NULL THEN
        RETURN QUERY SELECT '10', '실행 계획', 0::bigint, json_build_object('note', '이 DB 에 그 queryid 가 없습니다');
      ELSE
        FOR v_line IN EXECUTE 'EXPLAIN (GENERIC_PLAN, VERBOSE) ' || v_query LOOP
          v_no := v_no + 1;
          RETURN QUERY SELECT '10', '실행 계획', v_no, json_build_object('plan', v_line);
        END LOOP;
      END IF;
    EXCEPTION WHEN OTHERS THEN
      RETURN QUERY SELECT '10', '실행 계획', 0::bigint, json_build_object('error', SQLERRM, 'sql_state', SQLSTATE);
    END;
  END IF;
END;
$$;