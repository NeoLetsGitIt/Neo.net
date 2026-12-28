-- [Performance] 06 잠금 / 블로킹 / 데드락   (SQL Server: dbo.uspPerfLocking)
--   원인은 거의 항상 (1) 트랜잭션을 오래 쥠 [D5] (2) 잠금 순서가 다름 [D6]. 피크 구간에서 2~3초 간격으로 반복 실행한다.
--   [A] 잠금 분포 [B] 블로킹 체인 [C] 잠금 대기 종류 [D] 테이블별 잠금 [E] 데드락 카운터
--   [D1] 루트 블로커 [D2] 기다리는 행 [D3] 데드락 기록 설정 [D4] 잠금 표 사용량 (잠금 확대는 PostgreSQL 에 없음) [D5] 장기 트랜잭션 [D6] 세션별 보유 잠금
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_locking(
  p_section  text DEFAULT NULL,
  p_blocker_pid  integer DEFAULT NULL,   -- [D1] NULL = 다른 세션을 막고 있는 루트 전부
  p_long_tran_sec  integer DEFAULT 5   -- [D5] 이 초 이상 열린 트랜잭션만
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', '현재 잠금 분포', $q$
SELECT locktype, mode, granted, count(*) AS cnt FROM pg_locks WHERE pid <> pg_backend_pid() GROUP BY 1, 2, 3 ORDER BY granted, cnt DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', '블로킹 체인', $q$
SELECT a.pid AS blocked_pid, pg_blocking_pids(a.pid) AS blocked_by, now() - a.query_start AS waiting, a.wait_event, a.usename, a.application_name, left(a.query, 300) AS query,
       (SELECT left(b.query, 300) FROM pg_stat_activity AS b WHERE b.pid = (pg_blocking_pids(a.pid))[1]) AS blocker_query
FROM   pg_stat_activity AS a WHERE a.wait_event_type = 'Lock' AND cardinality(pg_blocking_pids(a.pid)) > 0 ORDER BY a.query_start
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', '잠금 대기 종류 (지금)', $q$
SELECT wait_event, count(*) AS sessions, max(now() - query_start) AS longest FROM pg_stat_activity WHERE wait_event_type = 'Lock' GROUP BY 1 ORDER BY 2 DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D', '테이블별 잠금 (상위 25)', $q$
SELECT l.relation::regclass::text AS object, count(*) FILTER (WHERE l.granted) AS granted, count(*) FILTER (WHERE NOT l.granted) AS waiting, array_agg(DISTINCT l.mode) AS modes
FROM   pg_locks AS l WHERE l.relation IS NOT NULL AND l.database = (SELECT oid FROM pg_database WHERE datname = current_database()) AND l.pid <> pg_backend_pid() GROUP BY l.relation ORDER BY 3 DESC, 2 DESC LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', '데드락 카운터 (누적)', $q$
SELECT datname, deadlocks, xact_commit, xact_rollback, stats_reset FROM pg_stat_database WHERE datname IS NOT NULL ORDER BY deadlocks DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 루트 블로커 상세', $q$
SELECT a.pid, a.usename, a.application_name, a.client_addr, a.state, now() - a.xact_start AS tx_age, now() - a.state_change AS in_state,
       (SELECT count(*) FROM pg_stat_activity AS w WHERE a.pid = ANY (pg_blocking_pids(w.pid))) AS blocking, left(a.query, 500) AS last_query
FROM   pg_stat_activity AS a
WHERE  a.pid = ($1)[1]::integer OR (($1)[1]::integer::int IS NULL AND cardinality(pg_blocking_pids(a.pid)) = 0 AND EXISTS (SELECT 1 FROM pg_stat_activity AS w WHERE a.pid = ANY (pg_blocking_pids(w.pid))))
ORDER  BY a.xact_start
$q$, NULL, ARRAY[p_blocker_pid::text, p_long_tran_sec::text]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2', 'DRILL: 기다리는 행 (ctid 로 조회: SELECT * FROM 테이블 WHERE ctid = ''(page,tuple)'')', $q$
SELECT t.pid, t.relation::regclass::text AS table_name, format('(%s,%s)', t.page, t.tuple) AS ctid, t.mode, t.granted, left(a.query, 300) AS query FROM pg_locks AS t JOIN pg_stat_activity AS a ON a.pid = t.pid WHERE t.locktype = 'tuple' ORDER BY t.pid
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: 데드락 · 잠금 대기 기록 설정 (내용은 서버 로그에만 남는다)', $q$
SELECT name, setting, unit FROM pg_settings WHERE name IN ('deadlock_timeout', 'log_lock_waits', 'lock_timeout', 'log_destination', 'log_directory', 'logging_collector') ORDER BY name
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4', 'DRILL: 잠금 표 사용량', $q$
SELECT (SELECT count(*) FROM pg_locks WHERE NOT fastpath) AS used, current_setting('max_locks_per_transaction')::int * (current_setting('max_connections')::int + current_setting('max_prepared_transactions')::int) AS capacity
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D5', 'DRILL: 장기 트랜잭션', $q$
SELECT pid, usename, application_name, state, now() - xact_start AS tx_age, now() - state_change AS in_state, backend_xid, backend_xmin, left(query, 300) AS last_query
FROM   pg_stat_activity WHERE xact_start < now() - make_interval(secs => ($1)[2]::integer) AND pid <> pg_backend_pid() ORDER BY xact_start
$q$, NULL, ARRAY[p_blocker_pid::text, p_long_tran_sec::text]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D6', 'DRILL: 세션별 보유 잠금 (여러 테이블을 쥔 세션 우선)', $q$
SELECT l.pid, count(DISTINCT l.relation) AS relations, count(*) AS locks, array_agg(DISTINCT l.relation::regclass::text) FILTER (WHERE l.mode NOT IN ('AccessShareLock')) AS written, max(a.state) AS state, now() - max(a.xact_start) AS tx_age
FROM   pg_locks AS l JOIN pg_stat_activity AS a ON a.pid = l.pid WHERE l.granted AND l.relation IS NOT NULL AND l.pid <> pg_backend_pid() GROUP BY l.pid ORDER BY 2 DESC LIMIT 25
$q$);
END;
$$;