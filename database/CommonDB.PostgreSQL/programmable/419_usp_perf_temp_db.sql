-- [Performance] 10 임시 공간   (SQL Server: dbo.uspPerfTempDb)
--   PostgreSQL 에는 tempdb 가 없다. 임시 테이블은 각 DB 의 pg_temp_* 스키마에, 정렬 · 해시가 넘친 것은 임시 파일(pgsql_tmp)에 생긴다.
--   [A] DB별 임시 파일 누적 [B] 지금 있는 임시 파일 [C] 임시 테이블을 쥔 세션 [D] 임시 파일 대기 [E] 카탈로그 부풀림 (임시 테이블을 자주 만들면 커짐)
--   [D1] 오래 도는 요청 [D2] 임시 파일을 쓰는 쿼리 [D3] 큰 임시 테이블 [D6] 임시 테이블을 만드는 함수  ([D4] [D5] 는 해당 기능 없음)
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_temp_db(
  p_section  text DEFAULT NULL,
  p_module_filter  text DEFAULT NULL   -- [D6] 함수 이름 LIKE 패턴
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', 'DB별 임시 파일 (누적)', $q$
SELECT datname, temp_files, pg_size_pretty(temp_bytes) AS temp_size, pg_size_pretty(temp_bytes / nullif(temp_files, 0)) AS avg_size, stats_reset FROM pg_stat_database WHERE datname IS NOT NULL ORDER BY temp_bytes DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', '지금 있는 임시 파일', $q$
SELECT name, pg_size_pretty(size) AS size, modification FROM pg_ls_tmpdir() ORDER BY pg_ls_tmpdir.size DESC LIMIT 50
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', '임시 테이블 스키마별 크기', $q$
SELECT n.nspname, count(*) AS objects, pg_size_pretty(sum(pg_relation_size(c.oid))) AS size FROM pg_class AS c JOIN pg_namespace AS n ON n.oid = c.relnamespace WHERE c.relpersistence = 't' AND c.relkind IN ('r', 'i', 't') GROUP BY 1 ORDER BY sum(pg_relation_size(c.oid)) DESC LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D', '임시 파일 대기 (지금)', $q$
SELECT wait_event, count(*) AS sessions FROM pg_stat_activity WHERE wait_event LIKE 'BufFile%' GROUP BY 1
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', '카탈로그 부풀림', $q$
SELECT relname, pg_size_pretty(pg_total_relation_size(relid)) AS size, n_live_tup, n_dead_tup, last_autovacuum FROM pg_stat_sys_tables WHERE relname IN ('pg_class', 'pg_attribute', 'pg_type', 'pg_depend', 'pg_statistic', 'pg_index') ORDER BY pg_total_relation_size(relid) DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 1초 이상 도는 요청', $q$
SELECT pid, datname, now() - query_start AS running, wait_event, left(query, 300) AS query FROM pg_stat_activity WHERE state = 'active' AND query_start < now() - interval '1 second' AND pid <> pg_backend_pid() ORDER BY query_start
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2', 'DRILL: 임시 파일을 쓰는 쿼리', $q$
SELECT queryid, calls, pg_size_pretty(temp_blks_written * 8192) AS temp_written, pg_size_pretty(temp_blks_written * 8192 / calls) AS avg_temp, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements WHERE temp_blks_written > 0 ORDER BY temp_blks_written DESC LIMIT 25
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: 큰 임시 테이블 상위 20', $q$
SELECT n.nspname, c.relname, pg_size_pretty(pg_total_relation_size(c.oid)) AS size FROM pg_class AS c JOIN pg_namespace AS n ON n.oid = c.relnamespace WHERE c.relpersistence = 't' AND c.relkind = 'r' ORDER BY pg_total_relation_size(c.oid) DESC LIMIT 20
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D6', 'DRILL: 임시 테이블을 만드는 함수', $q$
SELECT p.oid::regprocedure::text AS function, f.calls FROM pg_proc AS p LEFT JOIN pg_stat_user_functions AS f ON f.funcid = p.oid WHERE p.prosrc ~* '\mcreate\s+(local\s+)?temp(orary)?\s+table' AND (($1)[1]::text IS NULL OR p.proname LIKE ($1)[1]) ORDER BY f.calls DESC NULLS LAST, 1
$q$, NULL, ARRAY[p_module_filter]);
END;
$$;