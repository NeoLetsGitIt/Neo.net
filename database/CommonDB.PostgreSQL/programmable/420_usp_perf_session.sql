-- [Performance] 11 연결 / 세션 / 처리량   (SQL Server: dbo.uspPerfSession)
--   "DB 가 느린 것인가, 클라이언트가 못 받아가는 것인가" 를 가른다.
--   [A] 호스트 · 앱별 연결 [B] 세션 상태 [C] 처리량 [D] 클라이언트 대기 [E] 연결 속성(SSL)
--   [D1] 호스트 상세 [D2] 결과를 못 받아가는 세션 [D3] 장기 유휴 세션 [D4] 최근 1분 연결 [D5] 오래 도는 세션 [D6] 비정상 종료 누적
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_session(
  p_section  text DEFAULT NULL,
  p_host  text DEFAULT NULL   -- [D1] 클라이언트 주소. NULL = 연결이 가장 많은 주소
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', '호스트 / 앱별 연결 수', $q$
SELECT coalesce(host(client_addr), 'local') AS host, application_name, usename, datname, count(*) AS connections, count(*) FILTER (WHERE state = 'active') AS active, count(*) FILTER (WHERE state LIKE 'idle in tr%') AS idle_in_tx FROM pg_stat_activity WHERE backend_type = 'client backend' GROUP BY 1, 2, 3, 4 ORDER BY 5 DESC LIMIT 50
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', '세션 상태 분포', $q$
SELECT coalesce(state, '-') AS state, count(*) AS sessions, max(now() - state_change) AS longest, (SELECT current_setting('max_connections')) AS max_connections FROM pg_stat_activity WHERE backend_type = 'client backend' GROUP BY 1 ORDER BY 2 DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', '처리량 / 연결 카운터', $q$
SELECT datname, numbackends, xact_commit, xact_rollback, sessions, round((xact_commit + xact_rollback) / nullif(extract(epoch FROM now() - coalesce(stats_reset, pg_postmaster_start_time())), 0), 2) AS tx_per_sec FROM pg_stat_database WHERE datname IS NOT NULL ORDER BY xact_commit DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D', '클라이언트 대기 (지금)', $q$
SELECT wait_event, state, count(*) AS sessions FROM pg_stat_activity WHERE wait_event_type = 'Client' AND backend_type = 'client backend' GROUP BY 1, 2 ORDER BY 3 DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', '연결 속성 분포', $q$
SELECT s.ssl, s.version, s.cipher, count(*) AS connections FROM pg_stat_ssl AS s GROUP BY 1, 2, 3 ORDER BY 4 DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 호스트별 연결 상세', $q$
SELECT pid, usename, application_name, state, backend_start, now() - state_change AS in_state, left(query, 200) AS last_query FROM pg_stat_activity
WHERE  backend_type = 'client backend' AND coalesce(host(client_addr), 'local') = coalesce(($1)[1], (SELECT coalesce(host(a.client_addr), 'local') FROM pg_stat_activity AS a WHERE a.backend_type = 'client backend' GROUP BY 1 ORDER BY count(*) DESC LIMIT 1)) ORDER BY backend_start
$q$, NULL, ARRAY[p_host]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2', 'DRILL: 결과를 못 받아가는 세션', $q$
SELECT pid, application_name, client_addr, wait_event, now() - query_start AS running, left(query, 300) AS query FROM pg_stat_activity WHERE state = 'active' AND wait_event = 'ClientWrite' ORDER BY query_start
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: 장기 유휴 세션 (5분 이상)', $q$
SELECT pid, usename, application_name, client_addr, state, now() - state_change AS idle, left(query, 200) AS last_query FROM pg_stat_activity WHERE backend_type = 'client backend' AND state LIKE 'idle%' AND state_change < now() - interval '5 minutes' ORDER BY state_change
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4', 'DRILL: 최근 1분 안에 생긴 연결 (많으면 풀을 안 쓰는 것)', $q$
SELECT coalesce(host(client_addr), 'local') AS host, application_name, count(*) AS new_connections FROM pg_stat_activity WHERE backend_type = 'client backend' AND backend_start > now() - interval '1 minute' GROUP BY 1, 2 ORDER BY 3 DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D5', 'DRILL: 오래 도는 세션 상위 25', $q$
SELECT pid, usename, application_name, now() - query_start AS running, coalesce(wait_event_type || ':' || wait_event, 'CPU') AS wait, left(query, 300) AS query FROM pg_stat_activity WHERE state = 'active' AND pid <> pg_backend_pid() AND backend_type = 'client backend' ORDER BY query_start LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D6', 'DRILL: 비정상 종료 누적', $q$
SELECT datname, sessions, sessions_abandoned, sessions_fatal, sessions_killed, stats_reset FROM pg_stat_database WHERE datname IS NOT NULL ORDER BY sessions_abandoned + sessions_fatal + sessions_killed DESC
$q$);
END;
$$;