-- [Performance] 02 CPU / 세션   (SQL Server: dbo.uspPerfCpu)
--   PostgreSQL 은 CPU 사용률을 알려 주지 않는다. "대기 없이 실행 중(active 인데 wait_event 없음)" 을 CPU 를 쓰는 것으로 본다.
--   [A] DB별 활동 시간 [B] 지금 실행 중 / CPU 사용 세션 [C] CPU 대 대기 비율 [D] DB별 실행 시간 [E] 작업자 [F] LWLock(스핀락 자리)
--   [D1] 총 CPU 상위 쿼리 [D2] 현재 요청 [D3] 병렬 실행 [D4] 계획 수립 비율 [D5] 함수별 시간 (track_functions = pl/all)
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_cpu(
  p_section  text DEFAULT NULL,
  p_proc_filter  text DEFAULT NULL   -- [D5] 함수 이름 LIKE 패턴
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', 'DB별 활동 시간 (누적)', $q$
SELECT datname, round(session_time::numeric / 1000) AS session_sec, round(active_time::numeric / 1000) AS active_sec,
       round(idle_in_transaction_time::numeric / 1000) AS idle_in_tx_sec, stats_reset
FROM   pg_stat_database WHERE datname IS NOT NULL ORDER BY active_time DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', '지금 실행 중인 세션', $q$
SELECT count(*) FILTER (WHERE state = 'active') AS active, count(*) FILTER (WHERE state = 'active' AND wait_event IS NULL) AS on_cpu,
       count(*) FILTER (WHERE state = 'active' AND wait_event IS NOT NULL) AS waiting, count(*) AS total
FROM   pg_stat_activity WHERE backend_type IN ('client backend', 'parallel worker') AND pid <> pg_backend_pid()
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', 'CPU 대 대기 비율 (지금)', $q$
SELECT coalesce(wait_event_type, 'CPU') AS kind, count(*) AS sessions, round(100.0 * count(*) / sum(count(*)) OVER (), 1) AS pct
FROM   pg_stat_activity WHERE state = 'active' AND pid <> pg_backend_pid() GROUP BY 1 ORDER BY 2 DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D', 'DB별 실행 시간', $q$
SELECT d.datname, round(sum(s.total_exec_time)::numeric) AS exec_ms, sum(s.calls) AS calls,
       round((100.0 * sum(s.total_exec_time) / nullif(sum(sum(s.total_exec_time)) OVER (), 0))::numeric, 1) AS pct
FROM   pg_stat_statements AS s JOIN pg_database AS d ON d.oid = s.dbid GROUP BY d.datname ORDER BY 2 DESC
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', '작업자', $q$
SELECT current_setting('max_worker_processes')::int AS max_worker_processes, current_setting('max_parallel_workers')::int AS max_parallel_workers,
       count(*) FILTER (WHERE backend_type = 'parallel worker') AS parallel_workers, count(*) FILTER (WHERE backend_type = 'autovacuum worker') AS autovacuum_workers,
       current_setting('autovacuum_max_workers')::int AS autovacuum_max_workers
FROM   pg_stat_activity
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'F', 'LWLock 대기 (지금)', $q$
SELECT wait_event, count(*) AS sessions FROM pg_stat_activity WHERE wait_event_type = 'LWLock' GROUP BY 1 ORDER BY 2 DESC LIMIT 10
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 총 CPU 상위 25 쿼리 (실행 시간 - I/O 시간)', $q$
SELECT s.queryid, d.datname, s.calls, round((s.total_exec_time - x.io)::numeric, 1) AS cpu_ms, round(s.total_exec_time::numeric, 1) AS exec_ms,
       round(((s.total_exec_time - x.io) / s.calls)::numeric, 3) AS avg_cpu_ms, s.rows, left(regexp_replace(s.query, '\s+', ' ', 'g'), 500) AS query
FROM   pg_stat_statements AS s JOIN pg_database AS d ON d.oid = s.dbid
CROSS  JOIN LATERAL (SELECT coalesce((to_jsonb(s) ->> 'shared_blk_read_time')::float8, (to_jsonb(s) ->> 'blk_read_time')::float8, 0)
                          + coalesce((to_jsonb(s) ->> 'shared_blk_write_time')::float8, (to_jsonb(s) ->> 'blk_write_time')::float8, 0) AS io) AS x
WHERE  s.calls > 0 ORDER BY s.total_exec_time - x.io DESC LIMIT 25
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2', 'DRILL: 현재 실행 중 요청', $q$
SELECT pid, datname, usename, application_name, client_addr, now() - query_start AS running, coalesce(wait_event_type || ':' || wait_event, 'CPU') AS wait, left(query, 500) AS query
FROM   pg_stat_activity WHERE state = 'active' AND pid <> pg_backend_pid() AND backend_type = 'client backend' ORDER BY query_start
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: 지금 병렬로 도는 쿼리', $q$
SELECT l.pid, l.datname, count(w.pid) AS workers, now() - l.query_start AS running, left(l.query, 500) AS query
FROM   pg_stat_activity AS l JOIN pg_stat_activity AS w ON w.leader_pid = l.pid AND w.pid <> l.pid GROUP BY l.pid, l.datname, l.query_start, l.query ORDER BY 3 DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4', 'DRILL: 계획 수립 비율 (pg_stat_statements.track_planning = on 이어야 채워짐)', $q$
SELECT queryid, plans, calls, round(total_plan_time::numeric, 1) AS plan_ms, round(total_exec_time::numeric, 1) AS exec_ms,
       round((100.0 * total_plan_time / nullif(total_plan_time + total_exec_time, 0))::numeric, 1) AS plan_pct, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query
FROM   pg_stat_statements WHERE plans > 0 ORDER BY total_plan_time DESC LIMIT 25
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D5', 'DRILL: 함수별 시간 (자기 시간 순)', $q$
SELECT schemaname || '.' || funcname AS function, calls, round(total_time::numeric, 1) AS total_ms, round(self_time::numeric, 1) AS self_ms, round((self_time / nullif(calls, 0))::numeric, 3) AS avg_self_ms
FROM   pg_stat_user_functions WHERE (($1)[1]::text IS NULL OR funcname LIKE ($1)[1]) ORDER BY self_time DESC LIMIT 25
$q$, NULL, ARRAY[p_proc_filter]);
END;
$$;