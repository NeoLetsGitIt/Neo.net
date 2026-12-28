-- [Performance] 디스크 I/O   (SQL Server: dbo.uspPerfIo)
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_io('ALL');
DROP PROCEDURE IF EXISTS usp_perf_io;

DELIMITER //
CREATE PROCEDURE usp_perf_io(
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
    SELECT 'A' AS section, '파일 종류별 I/O' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT f.EVENT_NAME AS name, f.COUNT_READ AS read_count, ROUND(f.SUM_NUMBER_OF_BYTES_READ / 1048576, 1) AS read_mb, ROUND(f.AVG_TIMER_READ / 1e9, 3) AS avg_read_ms, f.COUNT_WRITE AS write_count, ROUND(f.SUM_NUMBER_OF_BYTES_WRITE / 1048576, 1) AS write_mb, ROUND(f.AVG_TIMER_WRITE / 1e9, 3) AS avg_write_ms, f.COUNT_MISC AS misc FROM performance_schema.file_summary_by_event_name AS f WHERE f.COUNT_STAR > 0 ORDER BY f.SUM_TIMER_WAIT DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, '파일별 I/O 상위 20' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT f.FILE_NAME AS file_name, f.COUNT_READ AS read_count, ROUND(f.SUM_NUMBER_OF_BYTES_READ / 1048576, 1) AS read_mb, ROUND(f.AVG_TIMER_READ / 1e9, 3) AS avg_read_ms, f.COUNT_WRITE AS write_count, ROUND(f.SUM_NUMBER_OF_BYTES_WRITE / 1048576, 1) AS write_mb, ROUND(f.AVG_TIMER_WRITE / 1e9, 3) AS avg_write_ms FROM performance_schema.file_summary_by_instance AS f ORDER BY f.SUM_TIMER_WAIT DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '대기 중인 InnoDB I/O' AS title;
    SELECT s.VARIABLE_NAME AS name, s.VARIABLE_VALUE AS value FROM performance_schema.global_status AS s WHERE s.VARIABLE_NAME LIKE 'Innodb%pending%' ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D') THEN
    SELECT 'D' AS section, '더티 페이지 · 플러시' AS title;
    SELECT ufn_perf_status('Innodb_buffer_pool_pages_dirty') AS dirty_pages, ufn_perf_status('Innodb_buffer_pool_pages_flushed') AS flushed_pages, ufn_perf_status('Innodb_data_fsyncs') AS data_fsyncs, ufn_perf_status('Innodb_dblwr_writes') AS doublewrite_writes, @@innodb_io_capacity AS io_capacity, @@innodb_io_capacity_max AS io_capacity_max;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, 'redo · binlog 쓰기' AS title;
    SELECT ROUND(ufn_perf_status('Innodb_os_log_written') / 1048576, 1) AS redo_mb, ufn_perf_status('Innodb_log_writes') AS redo_writes, ufn_perf_status('Innodb_os_log_fsyncs') AS redo_fsyncs, ufn_perf_status('Innodb_log_waits') AS log_buffer_waits, ufn_perf_status('Binlog_cache_use') AS binlog_cache_use, ufn_perf_status('Binlog_cache_disk_use') AS binlog_cache_disk_use;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 많이 읽는 문장 상위 20' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, d.SUM_ROWS_EXAMINED AS rows_examined, ROUND(d.SUM_ROWS_EXAMINED / d.COUNT_STAR) AS rows_per_exec, ROUND(d.SUM_TIMER_WAIT / 1e9, 1) AS total_ms, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d ORDER BY d.SUM_ROWS_EXAMINED DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 많이 바꾸는 문장 상위 20' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, d.SUM_ROWS_AFFECTED AS rows_affected, ROUND(d.SUM_TIMER_WAIT / 1e9, 1) AS total_ms, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.SUM_ROWS_AFFECTED > 0 ORDER BY d.SUM_ROWS_AFFECTED DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 지금 I/O 를 기다리는 스레드' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT t.PROCESSLIST_ID AS id, t.NAME AS thread_name, w.EVENT_NAME AS wait_name, ROUND(w.TIMER_WAIT / 1e9, 2) AS ms, w.OBJECT_NAME AS object_name FROM performance_schema.events_waits_current AS w JOIN performance_schema.threads AS t ON t.THREAD_ID = w.THREAD_ID WHERE w.EVENT_NAME LIKE 'wait/io/file/%' AND w.END_EVENT_ID IS NULL ORDER BY w.TIMER_WAIT DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D4') THEN
    SELECT 'D4' AS section, 'DRILL: 테이블별 I/O (상위 20)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT t.OBJECT_SCHEMA AS db, t.OBJECT_NAME AS table_name, t.COUNT_FETCH AS fetches, t.COUNT_INSERT AS inserts, t.COUNT_UPDATE AS updates, t.COUNT_DELETE AS deletes, ROUND(t.SUM_TIMER_WAIT / 1e9, 1) AS total_ms FROM performance_schema.table_io_waits_summary_by_table AS t WHERE t.COUNT_STAR > 0 ORDER BY t.SUM_TIMER_WAIT DESC LIMIT 20;
  END IF;
  END;
END//

DELIMITER ;