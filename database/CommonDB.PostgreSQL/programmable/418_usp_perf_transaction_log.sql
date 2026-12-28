-- [Performance] 09 트랜잭션 / WAL   (SQL Server: dbo.uspPerfTransactionLog)
--   (1) WAL 쓰기가 따라오는가 (2) 트랜잭션이 짧게 끝나는가 - 이 둘이 전부다.
--   [A] WAL 공간 [B] WAL 파일 [C] 활성 트랜잭션 [D-1] WAL 관련 대기 [D-2] WAL 카운터 [E] WAL 보관 [F] 격리 수준 설정
--   [D1] 가장 오래된 트랜잭션 [D2] WAL 상위 쿼리 [D3] 노는 채 열린 트랜잭션 [D4] 준비된 트랜잭션(2PC) [D5] WAL 삭제 · vacuum 을 막는 원인 [D6] 쓰기 함수
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_transaction_log(
  p_section  text DEFAULT NULL,
  p_proc_filter  text DEFAULT NULL   -- [D6] 함수 이름 LIKE 패턴
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', 'WAL 공간', $q$
SELECT count(*) AS files, pg_size_pretty(sum(size)) AS size, current_setting('max_wal_size') AS max_wal_size, current_setting('wal_keep_size') AS wal_keep_size, current_setting('checkpoint_timeout') AS checkpoint_timeout FROM pg_ls_waldir()
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', '최근 WAL 파일', $q$
SELECT name, pg_size_pretty(size) AS size, modification FROM pg_ls_waldir() ORDER BY modification DESC LIMIT 10
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', '활성 트랜잭션', $q$
SELECT pid, usename, state, now() - xact_start AS tx_age, backend_xid, backend_xmin, left(query, 300) AS query FROM pg_stat_activity WHERE xact_start IS NOT NULL AND pid <> pg_backend_pid() ORDER BY xact_start LIMIT 50
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D-1', 'WAL 관련 대기 (지금)', $q$
SELECT wait_event_type, wait_event, count(*) AS sessions FROM pg_stat_activity WHERE wait_event ILIKE '%wal%' AND wait_event_type <> 'Activity' GROUP BY 1, 2 ORDER BY 3 DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D-2', 'WAL 카운터 (누적)', $q$
SELECT * FROM pg_stat_wal
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', 'WAL 보관', $q$
SELECT current_setting('archive_mode') AS archive_mode, archived_count, last_archived_wal, last_archived_time, failed_count, last_failed_wal, last_failed_time FROM pg_stat_archiver
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'F', '격리 수준 설정', $q$
SELECT name, setting, source FROM pg_settings WHERE name IN ('default_transaction_isolation', 'default_transaction_read_only', 'synchronous_commit', 'idle_in_transaction_session_timeout', 'transaction_timeout')
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 가장 오래된 트랜잭션', $q$
SELECT pid, usename, application_name, client_addr, state, now() - xact_start AS tx_age, age(backend_xmin) AS xmin_age, left(query, 500) AS last_query FROM pg_stat_activity WHERE xact_start IS NOT NULL AND pid <> pg_backend_pid() ORDER BY xact_start LIMIT 1
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2', 'DRILL: WAL 상위 쿼리', $q$
SELECT queryid, calls, pg_size_pretty(wal_bytes) AS wal, pg_size_pretty(wal_bytes / calls) AS avg_wal, wal_fpi, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements WHERE wal_bytes > 0 ORDER BY wal_bytes DESC LIMIT 25
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: 노는 채 열린 트랜잭션 (앱 결함 의심)', $q$
SELECT pid, usename, application_name, client_addr, state, now() - state_change AS idle, now() - xact_start AS tx_age, left(query, 500) AS last_query FROM pg_stat_activity WHERE state LIKE 'idle in transaction%' ORDER BY state_change
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4', 'DRILL: 준비된 트랜잭션 (COMMIT PREPARED 를 기다림)', $q$
SELECT gid, prepared, now() - prepared AS age, owner, database FROM pg_prepared_xacts ORDER BY prepared
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D5', 'DRILL: WAL 삭제 · vacuum 을 막는 원인', $q$
SELECT '복제 슬롯' AS cause, slot_name AS name, active::text AS state, restart_lsn::text AS position, age(xmin) AS xmin_age FROM pg_replication_slots
UNION ALL SELECT '오래된 스냅샷', pid::text, state, NULL, age(backend_xmin) FROM pg_stat_activity WHERE backend_xmin IS NOT NULL AND pid <> pg_backend_pid()
UNION ALL SELECT 'WAL 보관 실패', last_failed_wal, last_failed_time::text, NULL, NULL FROM pg_stat_archiver WHERE last_failed_time > coalesce(last_archived_time, '-infinity') ORDER BY xmin_age DESC NULLS LAST
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D6', 'DRILL: 데이터를 바꾸는 함수 (상위 30)', $q$
SELECT p.oid::regprocedure::text AS function, f.calls, round(f.total_time::numeric, 1) AS total_ms, round((f.total_time / nullif(f.calls, 0))::numeric, 3) AS avg_ms FROM pg_proc AS p LEFT JOIN pg_stat_user_functions AS f ON f.funcid = p.oid
WHERE  p.prosrc ~* '\m(insert\s+into|update|delete\s+from|merge\s+into)\M' AND p.pronamespace NOT IN ('pg_catalog'::regnamespace, 'information_schema'::regnamespace) AND (($1)[1]::text IS NULL OR p.proname LIKE ($1)[1]) ORDER BY f.total_time DESC NULLS LAST, 1 LIMIT 30
$q$, NULL, ARRAY[p_proc_filter]);
END;
$$;