-- [Performance] 13 서버 상태 / 오류 / 운영 작업   (SQL Server: dbo.uspPerfHealth)
--   앞의 12개가 "빠른가" 라면 이건 "정상인가".
--   [A] 저장 공간 (남은 디스크 용량은 SQL 로 알 수 없음) [B] DB 상태 [C] WAL 보관 · 백업 [D] 체크섬 오류 [E] 예약 작업(pg_cron) [F] 복제 [F-2] 논리 구독 [G] 롤백 · 충돌
--   [D1] 실패한 예약 작업 [D3] 오류 로그 (log_error, 최근 7일) [D4] 트랜잭션 ID · 시퀀스 여유 [D5] 실행 중인 관리 명령  ([D2] 백업 소요 이력은 서버에 남지 않음)
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_health(
  p_section  text DEFAULT NULL
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', '저장 공간', $q$
SELECT 'database' AS kind, datname AS name, pg_size_pretty(pg_database_size(oid)) AS size FROM pg_database WHERE has_database_privilege(oid, 'CONNECT') UNION ALL SELECT 'tablespace', spcname, pg_size_pretty(pg_tablespace_size(oid)) FROM pg_tablespace ORDER BY 1, 2
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', '데이터베이스 상태 (xid_age 가 20억에 가까우면 쓰기가 멈춘다)', $q$
SELECT datname, datallowconn, datistemplate, age(datfrozenxid) AS xid_age, mxid_age(datminmxid) AS mxid_age, CASE WHEN age(datfrozenxid) > 1000000000 THEN '!! VACUUM FREEZE 필요' WHEN age(datfrozenxid) > current_setting('autovacuum_freeze_max_age')::int THEN '! autovacuum 이 못 따라감' ELSE 'OK' END AS verdict FROM pg_database ORDER BY age(datfrozenxid) DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', 'WAL 보관 · 백업', $q$
SELECT current_setting('archive_mode') AS archive_mode, a.last_archived_time, now() - a.last_archived_time AS since_last, a.failed_count, a.last_failed_time, (SELECT count(*) FROM pg_stat_progress_basebackup) AS running_basebackup FROM pg_stat_archiver AS a
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D', '체크섬 오류', $q$
SELECT datname, checksum_failures, checksum_last_failure, current_setting('data_checksums') AS data_checksums FROM pg_stat_database WHERE datname IS NOT NULL ORDER BY checksum_failures DESC NULLS LAST
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', '예약 작업 최근 실행', $q$
SELECT j.jobid, j.schedule, left(j.command, 200) AS command, j.active, r.status, r.start_time, r.end_time - r.start_time AS duration, left(r.return_message, 200) AS message FROM cron.job AS j LEFT JOIN LATERAL (SELECT * FROM cron.job_run_details AS d WHERE d.jobid = j.jobid ORDER BY d.start_time DESC LIMIT 1) AS r ON true ORDER BY j.jobid
$q$, 'pg_cron');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'F', '복제 상태', $q$
SELECT application_name, client_addr, state, sync_state, write_lag, flush_lag, replay_lag, pg_size_pretty(pg_wal_lsn_diff(sent_lsn, replay_lsn)) AS behind FROM pg_stat_replication
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'F-2', '논리 복제 구독 / 슬롯', $q$
SELECT 'subscription' AS kind, subname::text AS name, (pid IS NOT NULL)::text AS active, last_msg_receipt_time::text AS info FROM pg_stat_subscription UNION ALL SELECT 'slot', slot_name::text, active::text, coalesce(wal_status, '-') FROM pg_replication_slots
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'G', '롤백 · 충돌 누적', $q$
SELECT datname, xact_rollback, round(100.0 * xact_rollback / nullif(xact_commit + xact_rollback, 0), 2) AS rollback_pct, deadlocks, conflicts, sessions_fatal, stats_reset FROM pg_stat_database WHERE datname IS NOT NULL ORDER BY xact_rollback DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 최근 실패한 예약 작업 (3일)', $q$
SELECT jobid, start_time, left(command, 200) AS command, left(return_message, 500) AS message FROM cron.job_run_details WHERE status = 'failed' AND start_time > now() - interval '3 days' ORDER BY start_time DESC LIMIT 50
$q$, 'pg_cron');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: 오류 로그 (log_error · 실패한 유지보수, 최근 7일)', $q$
SELECT error_time, error_procedure AS source, sql_state, left(error_message, 500) AS message FROM log_error WHERE error_time > now() - interval '7 days' UNION ALL SELECT start_time, procedure_name || ' ' || action, sql_state, left(error_message, 500) FROM log_maintenance WHERE status = 'FAILED' AND start_time > now() - interval '7 days' ORDER BY 1 DESC LIMIT 100
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4-1', 'DRILL: 트랜잭션 ID 가 오래된 테이블', $q$
SELECT c.oid::regclass::text AS table_name, age(c.relfrozenxid) AS xid_age, pg_size_pretty(pg_table_size(c.oid)) AS size FROM pg_class AS c WHERE c.relkind IN ('r', 'm', 't') AND c.relfrozenxid <> '0' ORDER BY age(c.relfrozenxid) DESC LIMIT 20
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4-2', 'DRILL: 시퀀스 여유', $q$
SELECT schemaname || '.' || sequencename AS sequence, last_value, max_value, round(100.0 * last_value / nullif(max_value, 0), 2) AS used_pct FROM pg_sequences WHERE last_value IS NOT NULL AND NOT cycle ORDER BY 4 DESC LIMIT 20
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D5', 'DRILL: 실행 중인 관리 명령', $q$
SELECT 'VACUUM' AS command, pid, relid::regclass::text AS object, phase, heap_blks_scanned AS done, heap_blks_total AS total FROM pg_stat_progress_vacuum WHERE datname = current_database()
UNION ALL SELECT command, pid, relid::regclass::text, phase, blocks_done, blocks_total FROM pg_stat_progress_create_index WHERE datname = current_database()
UNION ALL SELECT command, pid, relid::regclass::text, phase, heap_blks_scanned, heap_blks_total FROM pg_stat_progress_cluster WHERE datname = current_database()
UNION ALL SELECT 'BASE BACKUP', pid, NULL, phase, backup_streamed, backup_total FROM pg_stat_progress_basebackup
$q$);
END;
$$;