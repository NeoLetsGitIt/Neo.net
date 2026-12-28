DELIMITER //
-- [Performance] redo log / binlog / 트랜잭션   (SQL Server: dbo.uspPerfTransactionLog)
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_transaction_log('ALL', NULL);
CREATE OR REPLACE PROCEDURE usp_perf_transaction_log(
  IN p_section      VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_proc_filter  VARCHAR(128)   -- [D6] 프로시저 이름 LIKE 패턴
)
BEGIN
  BEGIN
  DECLARE v_error  TEXT;
  DECLARE CONTINUE HANDLER FOR SQLEXCEPTION
  BEGIN
    GET DIAGNOSTICS CONDITION 1 v_error = MESSAGE_TEXT;
    SELECT v_error AS error;
  END;

  IF ufn_perf_section_enabled(p_section, 'A') THEN
    SELECT 'A' AS section, '로그 공간' AS title;
    SELECT v.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value FROM information_schema.GLOBAL_VARIABLES AS v WHERE v.VARIABLE_NAME IN ('innodb_redo_log_capacity', 'innodb_log_file_size', 'innodb_log_buffer_size', 'log_bin', 'binlog_format', 'binlog_expire_logs_seconds', 'max_binlog_size', 'max_binlog_total_size', 'sync_binlog', 'innodb_flush_log_at_trx_commit') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, 'redo 사용량' AS title;
    SELECT ufn_perf_status('Innodb_lsn_current') AS lsn_current, ufn_perf_status('Innodb_lsn_last_checkpoint') AS lsn_last_checkpoint, ROUND(ufn_perf_status('Innodb_checkpoint_age') / 1048576, 1) AS checkpoint_age_mb, ROUND(ufn_perf_status('Innodb_checkpoint_max_age') / 1048576, 1) AS checkpoint_max_age_mb;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '활성 트랜잭션' AS title;
    SELECT t.trx_mysql_thread_id AS id, t.trx_state, t.trx_started, TIMESTAMPDIFF(SECOND, t.trx_started, NOW()) AS seconds, t.trx_rows_modified, t.trx_isolation_level FROM information_schema.INNODB_TRX AS t ORDER BY t.trx_started;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D') THEN
    SELECT 'D' AS section, '로그 카운터 (누적)' AS title;
    SELECT ROUND(ufn_perf_status('Innodb_os_log_written') / 1048576, 1) AS redo_mb, ufn_perf_status('Innodb_log_waits') AS log_buffer_waits, ufn_perf_status('Com_commit') AS commits, ufn_perf_status('Com_rollback') AS rollbacks, ufn_perf_status('Binlog_cache_use') AS binlog_cache_use, ufn_perf_status('Binlog_cache_disk_use') AS binlog_cache_disk_use;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, 'undo 이력 길이 (길면 오래된 트랜잭션이 정리를 막고 있다)' AS title;
    SELECT m.NAME AS name, m.COUNT AS value FROM information_schema.INNODB_METRICS AS m WHERE m.NAME = 'trx_rseg_history_len';
  END IF;
  IF ufn_perf_section_enabled(p_section, 'F') THEN
    SELECT 'F' AS section, '격리 수준' AS title;
    SELECT v.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value FROM information_schema.GLOBAL_VARIABLES AS v WHERE v.VARIABLE_NAME IN ('transaction_isolation', 'tx_isolation', 'autocommit', 'innodb_undo_log_truncate', 'innodb_max_undo_log_size') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 가장 오래된 트랜잭션' AS title;
    SELECT t.trx_mysql_thread_id AS id, p.USER AS user, p.HOST AS host, p.COMMAND AS command, t.trx_started, t.trx_rows_modified, t.trx_rows_locked, LEFT(COALESCE(t.trx_query, p.INFO), 500) AS query FROM information_schema.INNODB_TRX AS t LEFT JOIN information_schema.PROCESSLIST AS p ON p.ID = t.trx_mysql_thread_id ORDER BY t.trx_started LIMIT 5;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 많이 바꾸는 문장' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, d.SUM_ROWS_AFFECTED AS rows_affected, ROUND(d.SUM_ROWS_AFFECTED / d.COUNT_STAR, 1) AS rows_per_exec, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.SUM_ROWS_AFFECTED > 0 ORDER BY d.SUM_ROWS_AFFECTED DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 노는 채 열린 트랜잭션 (앱 결함 의심)' AS title;
    SELECT p.ID AS id, p.USER AS user, p.HOST AS host, p.DB AS db, p.TIME AS idle_seconds, t.trx_started, t.trx_rows_modified FROM information_schema.INNODB_TRX AS t JOIN information_schema.PROCESSLIST AS p ON p.ID = t.trx_mysql_thread_id WHERE p.COMMAND = 'Sleep' ORDER BY p.TIME DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D5') THEN
    SELECT 'D5' AS section, 'DRILL: 복제 상태에 따른 binlog 보존 (붙어 있는 복제 서버)' AS title;
    SELECT p.ID AS id, p.USER AS user, p.HOST AS host, p.TIME AS seconds, p.STATE AS state FROM information_schema.PROCESSLIST AS p WHERE p.COMMAND LIKE 'Binlog Dump%';
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D6') THEN
    SELECT 'D6' AS section, 'DRILL: 트랜잭션을 여는 프로시저 (현재 DB)' AS title;
    SELECT r.ROUTINE_NAME AS name, r.ROUTINE_DEFINITION REGEXP 'start[[:space:]]+transaction' AS opens_transaction, r.ROUTINE_DEFINITION REGEXP 'rollback' AS has_rollback, r.LAST_ALTERED AS last_altered FROM information_schema.ROUTINES AS r WHERE r.ROUTINE_SCHEMA = DATABASE() AND r.ROUTINE_DEFINITION REGEXP '(insert|update|delete|replace)[[:space:]]' AND (p_proc_filter IS NULL OR r.ROUTINE_NAME LIKE p_proc_filter) ORDER BY 2 DESC, 1 LIMIT 30;
  END IF;
  END;
END//
DELIMITER ;
