-- [Performance] CPU / 실행 시간   (SQL Server: dbo.uspPerfCpu)
--   서버가 SQL 로 CPU 사용률을 알려 주지 않는다. 실행 시간과 읽은 행 수로 본다.
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_cpu('ALL', NULL);
DROP PROCEDURE IF EXISTS usp_perf_cpu;

DELIMITER //
CREATE PROCEDURE usp_perf_cpu(
  IN p_section      VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_proc_filter  VARCHAR(128)   -- [D5] 프로시저 이름 LIKE 패턴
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
    SELECT 'A' AS section, '동시에 실행 중인 스레드' AS title;
    SELECT ufn_perf_status('Threads_running') AS threads_running, ufn_perf_status('Threads_connected') AS threads_connected, ufn_perf_status('Questions') AS questions, ROUND(ufn_perf_status('Questions') / GREATEST(ufn_perf_status('Uptime'), 1), 1) AS questions_per_sec, ufn_perf_status('Slow_queries') AS slow_queries;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, '지금 실행 중인 세션' AS title;
    SELECT p.ID AS id, p.USER AS user, p.HOST AS host, p.DB AS db, p.TIME AS seconds, p.STATE AS state, LEFT(p.INFO, 500) AS query FROM performance_schema.processlist AS p WHERE p.COMMAND NOT IN ('Sleep', 'Daemon', 'Binlog Dump') AND p.ID <> CONNECTION_ID() ORDER BY p.TIME DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '읽은 행 (CPU 를 많이 쓰는 원인)' AS title;
    SELECT s.VARIABLE_NAME AS name, s.VARIABLE_VALUE AS total, ROUND(s.VARIABLE_VALUE / GREATEST(ufn_perf_status('Uptime'), 1), 1) AS per_sec FROM performance_schema.global_status AS s WHERE s.VARIABLE_NAME IN ('Handler_read_first', 'Handler_read_key', 'Handler_read_next', 'Handler_read_rnd', 'Handler_read_rnd_next', 'Sort_rows', 'Select_scan', 'Select_full_join', 'Innodb_rows_read') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D') THEN
    SELECT 'D' AS section, 'DB별 실행 시간' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, SUM(d.COUNT_STAR) AS execs, ROUND(SUM(d.SUM_TIMER_WAIT) / 1e12, 1) AS total_sec, ROUND(SUM(d.SUM_LOCK_TIME) / 1e12, 1) AS lock_sec, SUM(d.SUM_ROWS_EXAMINED) AS rows_examined FROM performance_schema.events_statements_summary_by_digest AS d GROUP BY d.SCHEMA_NAME ORDER BY 3 DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, '스레드' AS title;
    SELECT s.VARIABLE_NAME AS name, s.VARIABLE_VALUE AS value FROM performance_schema.global_status AS s WHERE s.VARIABLE_NAME LIKE 'Threads%' OR s.VARIABLE_NAME = 'Slow_launch_threads' ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'F') THEN
    SELECT 'F' AS section, 'InnoDB 스핀 · 래치' AS title;
    SELECT m.NAME AS name, m.COUNT AS total FROM information_schema.INNODB_METRICS AS m WHERE m.NAME LIKE 'innodb_rwlock%' OR m.SUBSYSTEM = 'latch' ORDER BY 2 DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 총 실행 시간 상위 25 문장' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, ROUND(d.SUM_TIMER_WAIT / 1e9, 1) AS total_ms, ROUND(d.AVG_TIMER_WAIT / 1e9, 2) AS avg_ms, d.SUM_ROWS_EXAMINED AS rows_examined, d.SUM_ROWS_SENT AS rows_sent, d.DIGEST AS digest, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d ORDER BY d.SUM_TIMER_WAIT DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 현재 실행 중 문장의 진행' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT t.PROCESSLIST_ID AS id, ROUND(e.TIMER_WAIT / 1e9, 1) AS ms, e.ROWS_EXAMINED AS rows_examined, e.ROWS_SENT AS rows_sent, e.CREATED_TMP_DISK_TABLES AS tmp_disk_tables, e.NO_INDEX_USED AS no_index, LEFT(e.SQL_TEXT, 500) AS query FROM performance_schema.events_statements_current AS e JOIN performance_schema.threads AS t ON t.THREAD_ID = e.THREAD_ID WHERE e.END_EVENT_ID IS NULL AND t.PROCESSLIST_ID <> CONNECTION_ID() ORDER BY e.TIMER_WAIT DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 읽은 행에 비해 돌려준 행이 적은 문장' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, d.SUM_ROWS_EXAMINED AS rows_examined, d.SUM_ROWS_SENT + d.SUM_ROWS_AFFECTED AS rows_used, ROUND(d.SUM_ROWS_EXAMINED / GREATEST(d.SUM_ROWS_SENT + d.SUM_ROWS_AFFECTED, 1)) AS ratio, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.SUM_ROWS_EXAMINED > 1000 ORDER BY d.SUM_ROWS_EXAMINED DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D4') THEN
    SELECT 'D4' AS section, 'DRILL: 문장 준비 횟수 (매번 다시 준비하면 CPU 낭비)' AS title;
    SELECT ufn_perf_status('Com_stmt_prepare') AS stmt_prepare, ufn_perf_status('Com_stmt_execute') AS stmt_execute, ufn_perf_status('Prepared_stmt_count') AS prepared_now, ROUND(ufn_perf_status('Com_stmt_execute') / NULLIF(ufn_perf_status('Com_stmt_prepare'), 0), 1) AS exec_per_prepare;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D5') THEN
    SELECT 'D5' AS section, 'DRILL: 프로시저별 시간' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT p.OBJECT_SCHEMA AS db, p.OBJECT_NAME AS name, p.OBJECT_TYPE AS object_type, p.COUNT_STAR AS execs, ROUND(p.SUM_TIMER_WAIT / 1e9, 1) AS total_ms, ROUND(p.AVG_TIMER_WAIT / 1e9, 2) AS avg_ms, p.SUM_ROWS_EXAMINED AS rows_examined FROM performance_schema.events_statements_summary_by_program AS p WHERE p.OBJECT_SCHEMA NOT IN ('mysql', 'sys') AND (p_proc_filter IS NULL OR p.OBJECT_NAME LIKE p_proc_filter) ORDER BY p.SUM_TIMER_WAIT DESC LIMIT 30;
  END IF;
  END;
END//

DELIMITER ;