-- [Performance] 잠금 / 블로킹   (SQL Server: dbo.uspPerfLocking)
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_locking('ALL', NULL, NULL);
DROP PROCEDURE IF EXISTS usp_perf_locking;

DELIMITER //
CREATE PROCEDURE usp_perf_locking(
  IN p_section        VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_blocker_id     BIGINT,        -- [D1] 연결 번호. NULL = 다른 세션을 막고 있는 연결 전부
  IN p_long_tran_sec  INT            -- [D5] 이 초 이상 열린 트랜잭션만 (NULL = 5)
)
BEGIN
  DECLARE v_long  INT DEFAULT COALESCE(p_long_tran_sec, 5);
  BEGIN
  DECLARE v_error  TEXT;
  DECLARE CONTINUE HANDLER FOR SQLEXCEPTION
  BEGIN
    GET DIAGNOSTICS CONDITION 1 v_error = MESSAGE_TEXT;
    SELECT v_error AS error;
  END;

  IF ufn_perf_section_enabled(p_section, 'A') THEN
    SELECT 'A' AS section, '현재 행 잠금 분포' AS title;
    SELECT l.OBJECT_SCHEMA AS db, l.OBJECT_NAME AS table_name, l.LOCK_TYPE AS lock_type, l.LOCK_MODE AS lock_mode, l.LOCK_STATUS AS lock_status, COUNT(*) AS locks FROM performance_schema.data_locks AS l GROUP BY l.OBJECT_SCHEMA, l.OBJECT_NAME, l.LOCK_TYPE, l.LOCK_MODE, l.LOCK_STATUS ORDER BY 6 DESC LIMIT 50;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, '블로킹 (기다리는 쪽 → 막는 쪽)' AS title;
    SELECT w.waiting_pid, w.wait_age_secs, w.waiting_query, w.locked_table, w.locked_index, w.waiting_lock_mode, w.blocking_pid, w.blocking_trx_age, w.blocking_query, w.blocking_lock_mode, w.sql_kill_blocking_connection FROM sys.innodb_lock_waits AS w ORDER BY w.wait_age_secs DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '메타데이터 잠금 대기 (ALTER · LOCK TABLES)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT m.OBJECT_TYPE AS object_type, m.OBJECT_SCHEMA AS db, m.OBJECT_NAME AS name, m.LOCK_TYPE AS lock_type, m.LOCK_STATUS AS lock_status, t.PROCESSLIST_ID AS id, t.PROCESSLIST_TIME AS seconds, LEFT(t.PROCESSLIST_INFO, 300) AS query FROM performance_schema.metadata_locks AS m JOIN performance_schema.threads AS t ON t.THREAD_ID = m.OWNER_THREAD_ID WHERE m.OBJECT_TYPE = 'TABLE' AND t.PROCESSLIST_ID <> CONNECTION_ID() ORDER BY m.LOCK_STATUS = 'PENDING' DESC, t.PROCESSLIST_TIME DESC LIMIT 50;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D') THEN
    SELECT 'D' AS section, '행 잠금 카운터 (누적)' AS title;
    SELECT ufn_perf_status('Innodb_row_lock_waits') AS row_lock_waits, ufn_perf_status('Innodb_row_lock_time') AS row_lock_ms, ufn_perf_status('Innodb_row_lock_time_avg') AS avg_ms, ufn_perf_status('Innodb_row_lock_time_max') AS max_ms, ufn_perf_status('Innodb_row_lock_current_waits') AS waiting_now, ufn_perf_status('Table_locks_waited') AS table_locks_waited;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, '데드락 · 시간 초과 카운터 (누적)' AS title;
    SELECT m.NAME AS name, m.COUNT AS total FROM information_schema.INNODB_METRICS AS m WHERE m.NAME IN ('lock_deadlocks', 'lock_timeouts', 'lock_deadlock_false_positives', 'lock_rec_lock_waits', 'lock_table_lock_waits') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 막고 있는 연결 상세' AS title;
    SELECT p.ID AS id, p.USER AS user, p.HOST AS host, p.DB AS db, p.COMMAND AS command, p.TIME AS seconds, t.trx_started, t.trx_rows_locked, t.trx_rows_modified, LEFT(p.INFO, 500) AS query FROM information_schema.INNODB_TRX AS t JOIN performance_schema.processlist AS p ON p.ID = t.trx_mysql_thread_id WHERE IF(p_blocker_id IS NULL, t.trx_mysql_thread_id IN (SELECT w.blocking_pid FROM sys.innodb_lock_waits AS w), t.trx_mysql_thread_id = p_blocker_id);
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 기다리는 행' AS title;
    SELECT l.OBJECT_SCHEMA AS db, l.OBJECT_NAME AS table_name, l.INDEX_NAME AS index_name, l.LOCK_MODE AS lock_mode, l.LOCK_DATA AS lock_data, t.PROCESSLIST_ID AS id FROM performance_schema.data_locks AS l JOIN performance_schema.threads AS t ON t.THREAD_ID = l.THREAD_ID WHERE l.LOCK_STATUS = 'WAITING';
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 데드락 기록 설정 (내용은 SHOW ENGINE INNODB STATUS 와 오류 로그에만 있다)' AS title;
    SELECT v.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value FROM performance_schema.global_variables AS v WHERE v.VARIABLE_NAME IN ('innodb_print_all_deadlocks', 'innodb_deadlock_detect', 'innodb_lock_wait_timeout', 'innodb_rollback_on_timeout', 'lock_wait_timeout') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D4') THEN
    SELECT 'D4' AS section, 'DRILL: 잠금 메모리' AS title;
    SELECT SUM(t.trx_lock_structs) AS lock_structs, SUM(t.trx_rows_locked) AS rows_locked, ROUND(SUM(t.trx_lock_memory_bytes) / 1048576, 2) AS lock_mb FROM information_schema.INNODB_TRX AS t;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D5') THEN
    SELECT 'D5' AS section, 'DRILL: 장기 트랜잭션' AS title;
    SELECT t.trx_mysql_thread_id AS id, t.trx_state, t.trx_started, TIMESTAMPDIFF(SECOND, t.trx_started, NOW()) AS seconds, t.trx_rows_locked, t.trx_rows_modified, t.trx_isolation_level, LEFT(t.trx_query, 500) AS query FROM information_schema.INNODB_TRX AS t WHERE t.trx_started <= NOW() - INTERVAL v_long SECOND ORDER BY t.trx_started;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D6') THEN
    SELECT 'D6' AS section, 'DRILL: 잠금을 많이 쥔 트랜잭션' AS title;
    SELECT t.trx_mysql_thread_id AS id, t.trx_tables_locked, t.trx_rows_locked, t.trx_lock_structs, t.trx_rows_modified, TIMESTAMPDIFF(SECOND, t.trx_started, NOW()) AS seconds FROM information_schema.INNODB_TRX AS t ORDER BY t.trx_rows_locked DESC LIMIT 25;
  END IF;
  END;
END//

DELIMITER ;