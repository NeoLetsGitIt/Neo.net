-- [Performance] 상태 점검   (SQL Server: dbo.uspPerfHealth)
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_health('ALL');
DROP PROCEDURE IF EXISTS usp_perf_health;

DELIMITER //
CREATE PROCEDURE usp_perf_health(
  IN p_section  VARCHAR(100)   -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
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
    SELECT 'A' AS section, '저장 공간' AS title;
    SELECT t.TABLE_SCHEMA AS db, ROUND(SUM(t.DATA_LENGTH) / 1048576, 1) AS data_mb, ROUND(SUM(t.INDEX_LENGTH) / 1048576, 1) AS index_mb, ROUND(SUM(t.DATA_FREE) / 1048576, 1) AS free_mb FROM information_schema.TABLES AS t WHERE t.TABLE_TYPE = 'BASE TABLE' GROUP BY t.TABLE_SCHEMA ORDER BY 2 DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, 'InnoDB 가 아닌 테이블 (장애 때 복구되지 않는다)' AS title;
    SELECT t.TABLE_SCHEMA AS db, t.TABLE_NAME AS table_name, t.ENGINE AS engine, t.TABLE_ROWS AS approx_rows FROM information_schema.TABLES AS t WHERE t.TABLE_TYPE = 'BASE TABLE' AND t.ENGINE <> 'InnoDB' AND t.TABLE_SCHEMA NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema');
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, 'binlog' AS title;
    SELECT @@log_bin AS log_bin, @@binlog_format AS binlog_format, @@binlog_expire_logs_seconds AS expire_seconds, @@sync_binlog AS sync_binlog, @@server_id AS server_id, @@global.read_only AS read_only;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, '예약 이벤트' AS title;
    SELECT e.EVENT_SCHEMA AS db, e.EVENT_NAME AS name, e.STATUS AS status, e.LAST_EXECUTED AS last_executed, e.INTERVAL_VALUE AS interval_value, e.INTERVAL_FIELD AS interval_field, @@event_scheduler AS event_scheduler FROM information_schema.EVENTS AS e ORDER BY 1, 2;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'F') THEN
    SELECT 'F' AS section, '복제 상태' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT c.CHANNEL_NAME AS channel, c.HOST AS source_host, c.PORT AS source_port, a.SERVICE_STATE AS applier_state FROM performance_schema.replication_connection_configuration AS c LEFT JOIN performance_schema.replication_applier_status AS a ON a.CHANNEL_NAME = c.CHANNEL_NAME;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'G') THEN
    SELECT 'G' AS section, '오류로 끝난 연결 · 롤백 누적' AS title;
    SELECT ufn_perf_status('Aborted_clients') AS aborted_clients, ufn_perf_status('Aborted_connects') AS aborted_connects, ufn_perf_status('Com_rollback') AS rollbacks, ufn_perf_status('Handler_rollback') AS handler_rollbacks;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 서버 오류 로그 (경고 이상, 최근 50)' AS title;
    SELECT e.LOGGED AS logged, e.PRIO AS prio, e.ERROR_CODE AS error_code, e.SUBSYSTEM AS subsystem, LEFT(e.DATA, 500) AS message FROM performance_schema.error_log AS e WHERE e.PRIO IN ('Error', 'Warning') ORDER BY e.LOGGED DESC LIMIT 50;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2-2' AS section, 'DRILL: 오류 번호별 발생 횟수' AS title;
    SELECT e.ERROR_NUMBER AS error_number, e.ERROR_NAME AS error_name, e.SQL_STATE AS sql_state, e.SUM_ERROR_RAISED AS raised, e.LAST_SEEN AS last_seen FROM performance_schema.events_errors_summary_global_by_error AS e WHERE e.SUM_ERROR_RAISED > 0 ORDER BY e.SUM_ERROR_RAISED DESC LIMIT 30;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 오류 로그 (log_error · 실패한 유지보수, 최근 7일)' AS title;
    SELECT 'log_error' AS source, e.error_time AS at, e.error_procedure AS name, e.sql_state, e.error_message FROM log_error AS e WHERE e.error_time >= UTC_TIMESTAMP() - INTERVAL 7 DAY
    UNION ALL SELECT 'log_maintenance', m.start_time, m.procedure_name, m.sql_state, m.error_message FROM log_maintenance AS m WHERE m.`status` = 'FAILED' AND m.start_time >= UTC_TIMESTAMP() - INTERVAL 7 DAY ORDER BY 2 DESC LIMIT 100;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D4') THEN
    SELECT 'D4' AS section, 'DRILL: AUTO_INCREMENT 여유' AS title;
    SELECT c.TABLE_SCHEMA AS db, c.TABLE_NAME AS table_name, c.COLUMN_NAME AS column_name, c.COLUMN_TYPE AS column_type, t.AUTO_INCREMENT AS next_value,
           ROUND(100 * t.AUTO_INCREMENT / (CASE c.DATA_TYPE WHEN 'tinyint' THEN 127 WHEN 'smallint' THEN 32767 WHEN 'mediumint' THEN 8388607 WHEN 'int' THEN 2147483647 ELSE 9223372036854775807 END * IF(c.COLUMN_TYPE LIKE '%unsigned%', 2, 1)), 2) AS used_pct
    FROM   information_schema.COLUMNS AS c JOIN information_schema.TABLES AS t ON t.TABLE_SCHEMA = c.TABLE_SCHEMA AND t.TABLE_NAME = c.TABLE_NAME
    WHERE  c.EXTRA LIKE '%auto_increment%' AND t.AUTO_INCREMENT IS NOT NULL AND c.TABLE_SCHEMA NOT IN ('mysql', 'sys') ORDER BY 6 DESC LIMIT 30;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D5') THEN
    SELECT 'D5' AS section, 'DRILL: 실행 중인 관리 명령' AS title;
    SELECT p.ID AS id, p.TIME AS seconds, p.STATE AS state, LEFT(p.INFO, 300) AS command FROM performance_schema.processlist AS p WHERE p.INFO REGEXP '^[[:space:]]*(alter|analyze|optimize|check|repair|create index|load data)' ORDER BY p.TIME DESC;
  END IF;
  END;
END//

DELIMITER ;