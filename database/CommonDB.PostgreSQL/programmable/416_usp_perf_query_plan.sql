-- [Performance] 07 쿼리 / 함수 / 실행계획   (SQL Server: dbo.uspPerfQueryPlan)
--   총합(total)과 호출당(avg)을 항상 같이 본다. 대부분 pg_stat_statements 확장이 필요하다. 계획 자체는 저장되지 않는다 → usp_perf_query_store [10].
--   [A] 함수 실행 통계 [B-1] 총 시간 [B-2] 호출당 시간 [B-3] 실행 횟수 [B-4] 쓰기 [C] 문장 통계 요약 [E] 처리량
--   [D1] 함수 안의 문장 [D2] 계획 경고 신호 [D3] 시간 편차가 큰 쿼리 (파라미터 스니핑 자리) [D5] 같은 문장 · 여러 queryid [D6] 계획 강제 설정 [D7] 함수 안티패턴
--   ([D] · [D4] Query Store 는 usp_perf_query_store [3] · [4] 로 합쳤다)
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_query_plan(
  p_section  text DEFAULT NULL,
  p_module_filter  text DEFAULT NULL   -- [D7] 함수 이름 LIKE 패턴
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', '함수 실행 통계 상위 30 (track_functions = pl/all)', $q$
SELECT schemaname || '.' || funcname AS function, calls, round(total_time::numeric, 1) AS total_ms, round((total_time / nullif(calls, 0))::numeric, 3) AS avg_ms, round(self_time::numeric, 1) AS self_ms FROM pg_stat_user_functions ORDER BY total_time DESC LIMIT 30
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B-1', '총 실행 시간 상위 20', $q$
SELECT queryid, calls, round(total_exec_time::numeric, 1) AS total_ms, round(mean_exec_time::numeric, 3) AS avg_ms, rows, shared_blks_hit + shared_blks_read AS logical_blks, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements ORDER BY total_exec_time DESC LIMIT 20
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B-2', '호출당 시간 상위 20 (100회 이상)', $q$
SELECT queryid, calls, round(mean_exec_time::numeric, 3) AS avg_ms, round(max_exec_time::numeric, 1) AS max_ms, rows / calls AS avg_rows, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements WHERE calls >= 100 ORDER BY mean_exec_time DESC LIMIT 20
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B-3', '실행 횟수 상위 20', $q$
SELECT s.queryid, s.calls, round(s.calls / nullif(extract(epoch FROM now() - i.stats_reset), 0), 2) AS calls_per_sec, round(s.mean_exec_time::numeric, 3) AS avg_ms, left(regexp_replace(s.query, '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements AS s CROSS JOIN pg_stat_statements_info AS i ORDER BY s.calls DESC LIMIT 20
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B-4', '쓰기(WAL) 상위 20', $q$
SELECT queryid, calls, pg_size_pretty(wal_bytes) AS wal, shared_blks_dirtied, round(mean_exec_time::numeric, 3) AS avg_ms, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements WHERE wal_bytes > 0 ORDER BY wal_bytes DESC LIMIT 20
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', '문장 통계 요약', $q$
SELECT count(*) AS statements, sum(calls) AS calls, count(*) FILTER (WHERE calls = 1) AS single_use, round(100.0 * count(*) FILTER (WHERE calls = 1) / nullif(count(*), 0), 1) AS single_use_pct FROM pg_stat_statements
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', '처리량 카운터 (누적)', $q$
SELECT datname, xact_commit, xact_rollback, tup_returned, tup_fetched, tup_inserted, tup_updated, tup_deleted, stats_reset FROM pg_stat_database WHERE datname = current_database()
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 함수 안에서 실행된 문장 상위 25 (pg_stat_statements.track = all)', $q$
SELECT queryid, calls, round(total_exec_time::numeric, 1) AS total_ms, round(mean_exec_time::numeric, 3) AS avg_ms, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements WHERE NOT toplevel ORDER BY total_exec_time DESC LIMIT 25
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2', 'DRILL: 계획 경고 신호 (디스크로 넘침 / 읽은 블록에 비해 행이 적음)', $q$
SELECT queryid, calls, CASE WHEN temp_blks_written > 0 THEN '정렬 · 해시가 디스크로 넘침 (work_mem)' ELSE '읽은 블록에 비해 결과 행이 매우 적음 (인덱스 검토)' END AS warning,
       temp_blks_written, shared_blks_hit + shared_blks_read AS logical_blks, rows, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query
FROM   pg_stat_statements WHERE temp_blks_written > 0 OR (shared_blks_hit + shared_blks_read) > 1000 * greatest(rows, calls) ORDER BY total_exec_time DESC LIMIT 25
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: 시간 편차가 큰 쿼리', $q$
SELECT queryid, calls, round(min_exec_time::numeric, 3) AS min_ms, round(mean_exec_time::numeric, 3) AS avg_ms, round(max_exec_time::numeric, 3) AS max_ms, round((stddev_exec_time / nullif(mean_exec_time, 0))::numeric, 2) AS variation, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query
FROM   pg_stat_statements WHERE calls >= 10 AND stddev_exec_time > mean_exec_time ORDER BY stddev_exec_time * calls DESC LIMIT 25
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D5', 'DRILL: 모양이 같은 문장 · 여러 queryid (IN 목록 길이, 스키마 차이 등)', $q$
SELECT left(regexp_replace(regexp_replace(query, '\$\d+(\s*,\s*\$\d+)*', '$n', 'g'), '\s+', ' ', 'g'), 300) AS query, count(DISTINCT queryid) AS variants, sum(calls) AS calls FROM pg_stat_statements GROUP BY 1 HAVING count(DISTINCT queryid) > 1 ORDER BY 2 DESC LIMIT 25
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D6', 'DRILL: 계획에 영향을 주는 설정', $q$
SELECT name, setting, source FROM pg_settings WHERE name = 'plan_cache_mode' OR name LIKE 'pg_hint_plan.%' OR (name LIKE 'enable_%' AND setting = 'off') ORDER BY name
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D7', 'DRILL: 함수 안티패턴 정적 탐지', $q$
SELECT p.oid::regprocedure::text AS function, v.issue
FROM   pg_proc AS p JOIN pg_language AS l ON l.oid = p.prolang AND l.lanname IN ('sql', 'plpgsql')
CROSS  JOIN LATERAL (SELECT regexp_replace(regexp_replace(p.prosrc, '--[^\n]*', '', 'g'), '/\*.*?\*/', '', 'g') AS src) AS s
CROSS  JOIN LATERAL (VALUES (s.src ~* '\mselect\s+\*\s+from', 'SELECT *'), (s.src ~* '\mexecute\s+[^;]*\|\|' AND s.src !~* 'quote_(ident|literal|nullable)|\mformat\s*\(', '문자열을 이어 붙인 동적 SQL (삽입 위험)'),
                            (s.src ~* '\mnot\s+in\s*\(\s*select', 'NOT IN (SELECT) - NULL 과 성능 주의, NOT EXISTS 권장'), (s.src ~* '\mlike\s+''%', '앞이 % 인 LIKE - 인덱스를 못 씀'),
                            (s.src ~* '\mwhen\s+others\s+then\s+null\s*;', '예외를 삼킴 (WHEN OTHERS THEN NULL)'), (p.prosecdef AND NOT coalesce(p.proconfig::text ~ 'search_path', false), 'SECURITY DEFINER 인데 search_path 고정 없음')) AS v(hit, issue)
WHERE  v.hit AND p.pronamespace NOT IN ('pg_catalog'::regnamespace, 'information_schema'::regnamespace) AND (($1)[1]::text IS NULL OR p.proname LIKE ($1)[1])
AND    NOT EXISTS (SELECT 1 FROM pg_depend AS d WHERE d.objid = p.oid AND d.deptype = 'e') ORDER BY 1, 2
$q$, NULL, ARRAY[p_module_filter]);
END;
$$;