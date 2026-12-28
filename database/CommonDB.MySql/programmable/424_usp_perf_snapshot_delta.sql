-- [Performance] 구간 측정: 앞뒤 스냅샷의 차이   (SQL Server: dbo.uspPerfSnapshotDelta)
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_snapshot_delta('ALL', NULL);
DROP PROCEDURE IF EXISTS usp_perf_snapshot_delta;

DELIMITER //
CREATE PROCEDURE usp_perf_snapshot_delta(
  IN p_section         VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_sample_seconds  INT            -- 측정 구간 (1~3600 초, NULL = 10)
)
BEGIN
  DECLARE v_sec    INT DEFAULT COALESCE(p_sample_seconds, 10);
  DECLARE v_dummy  INT;
  IF v_sec NOT BETWEEN 1 AND 3600 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_sample_seconds 는 1~3600 입니다.', MYSQL_ERRNO = 50002;
  END IF;
  BEGIN
  DECLARE v_error  TEXT;
  DECLARE CONTINUE HANDLER FOR SQLEXCEPTION
  BEGIN
    GET DIAGNOSTICS CONDITION 1 v_error = MESSAGE_TEXT;
    SELECT v_error AS error;
  END;

  DROP TEMPORARY TABLE IF EXISTS tmp_perf_s1, tmp_perf_w1, tmp_perf_d1, tmp_perf_t1;
  CREATE TEMPORARY TABLE tmp_perf_s1 AS SELECT s.VARIABLE_NAME AS name, s.VARIABLE_VALUE AS v FROM (SELECT g.VARIABLE_NAME, g.VARIABLE_VALUE FROM performance_schema.global_status AS g
    UNION ALL SELECT CONCAT('Com_', CASE e.EVENT_NAME WHEN 'statement/com/Prepare' THEN 'stmt_prepare' WHEN 'statement/com/Execute' THEN 'stmt_execute' ELSE SUBSTRING(e.EVENT_NAME, 15) END), e.COUNT_STAR
    FROM performance_schema.events_statements_summary_global_by_event_name AS e WHERE e.EVENT_NAME LIKE 'statement/sql/%' OR e.EVENT_NAME IN ('statement/com/Prepare', 'statement/com/Execute')) AS s WHERE s.VARIABLE_VALUE REGEXP '^[0-9]+$';
  CREATE TEMPORARY TABLE tmp_perf_w1 AS SELECT w.EVENT_NAME AS name, w.COUNT_STAR AS n, w.SUM_TIMER_WAIT AS t FROM performance_schema.events_waits_summary_global_by_event_name AS w WHERE w.COUNT_STAR > 0;
  CREATE TEMPORARY TABLE tmp_perf_d1 AS SELECT d.SCHEMA_NAME AS db, d.DIGEST AS digest, d.COUNT_STAR AS n, d.SUM_TIMER_WAIT AS t, d.SUM_ROWS_EXAMINED AS r FROM performance_schema.events_statements_summary_by_digest AS d;
  CREATE TEMPORARY TABLE tmp_perf_t1 AS SELECT t.OBJECT_SCHEMA AS db, t.OBJECT_NAME AS name, t.COUNT_READ AS r, t.COUNT_WRITE AS w FROM performance_schema.table_io_waits_summary_by_table AS t WHERE t.COUNT_STAR > 0;
  SET v_dummy = SLEEP(v_sec);
  IF ufn_perf_section_enabled(p_section, '1') THEN
    SELECT '1' AS section, '처리량 (초당)' AS title;
    SELECT b.name, CAST(s.VARIABLE_VALUE AS DECIMAL(30,0)) - b.v AS delta, ROUND((CAST(s.VARIABLE_VALUE AS DECIMAL(30,0)) - b.v) / v_sec, 2) AS per_sec FROM tmp_perf_s1 AS b JOIN (SELECT g.VARIABLE_NAME, g.VARIABLE_VALUE FROM performance_schema.global_status AS g
    UNION ALL SELECT CONCAT('Com_', CASE e.EVENT_NAME WHEN 'statement/com/Prepare' THEN 'stmt_prepare' WHEN 'statement/com/Execute' THEN 'stmt_execute' ELSE SUBSTRING(e.EVENT_NAME, 15) END), e.COUNT_STAR
    FROM performance_schema.events_statements_summary_global_by_event_name AS e WHERE e.EVENT_NAME LIKE 'statement/sql/%' OR e.EVENT_NAME IN ('statement/com/Prepare', 'statement/com/Execute')) AS s ON s.VARIABLE_NAME = b.name WHERE b.name IN ('Questions', 'Com_select', 'Com_insert', 'Com_update', 'Com_delete', 'Com_commit', 'Com_rollback', 'Connections', 'Bytes_sent', 'Bytes_received', 'Slow_queries') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, '2') THEN
    SELECT '2' AS section, '대기 TOP 20' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT w.EVENT_NAME AS wait_name, w.COUNT_STAR - COALESCE(b.n, 0) AS waits, ROUND((w.SUM_TIMER_WAIT - COALESCE(b.t, 0)) / 1e9, 1) AS wait_ms FROM performance_schema.events_waits_summary_global_by_event_name AS w LEFT JOIN tmp_perf_w1 AS b ON b.name = w.EVENT_NAME WHERE w.SUM_TIMER_WAIT > COALESCE(b.t, 0) AND NOT ufn_perf_ignored_wait_types(w.EVENT_NAME) ORDER BY 3 DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, '3') THEN
    SELECT '3' AS section, 'InnoDB I/O · 잠금' AS title;
    SELECT b.name, CAST(s.VARIABLE_VALUE AS DECIMAL(30,0)) - b.v AS delta, ROUND((CAST(s.VARIABLE_VALUE AS DECIMAL(30,0)) - b.v) / v_sec, 2) AS per_sec FROM tmp_perf_s1 AS b JOIN (SELECT g.VARIABLE_NAME, g.VARIABLE_VALUE FROM performance_schema.global_status AS g
    UNION ALL SELECT CONCAT('Com_', CASE e.EVENT_NAME WHEN 'statement/com/Prepare' THEN 'stmt_prepare' WHEN 'statement/com/Execute' THEN 'stmt_execute' ELSE SUBSTRING(e.EVENT_NAME, 15) END), e.COUNT_STAR
    FROM performance_schema.events_statements_summary_global_by_event_name AS e WHERE e.EVENT_NAME LIKE 'statement/sql/%' OR e.EVENT_NAME IN ('statement/com/Prepare', 'statement/com/Execute')) AS s ON s.VARIABLE_NAME = b.name WHERE b.name IN ('Innodb_data_reads', 'Innodb_data_writes', 'Innodb_data_fsyncs', 'Innodb_os_log_written', 'Innodb_buffer_pool_reads', 'Innodb_buffer_pool_read_requests', 'Innodb_rows_read', 'Innodb_row_lock_waits', 'Innodb_row_lock_time', 'Handler_read_rnd_next', 'Created_tmp_disk_tables') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, '5') THEN
    SELECT '5' AS section, '상위 문장 (실행 시간 순 20)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR - COALESCE(b.n, 0) AS execs, ROUND((d.SUM_TIMER_WAIT - COALESCE(b.t, 0)) / 1e9, 1) AS total_ms, d.SUM_ROWS_EXAMINED - COALESCE(b.r, 0) AS rows_examined, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d LEFT JOIN tmp_perf_d1 AS b ON b.digest <=> d.DIGEST AND b.db <=> d.SCHEMA_NAME WHERE d.COUNT_STAR > COALESCE(b.n, 0) ORDER BY 3 DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, '6') THEN
    SELECT '6' AS section, '테이블 활동' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT t.OBJECT_SCHEMA AS db, t.OBJECT_NAME AS table_name, t.COUNT_READ - COALESCE(b.r, 0) AS read_count, t.COUNT_WRITE - COALESCE(b.w, 0) AS write_count FROM performance_schema.table_io_waits_summary_by_table AS t LEFT JOIN tmp_perf_t1 AS b ON b.db = t.OBJECT_SCHEMA AND b.name = t.OBJECT_NAME WHERE t.COUNT_STAR > COALESCE(b.r + b.w, 0) ORDER BY 3 DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, '7') THEN
    SELECT '7' AS section, '요약 판정' AS title;
    SELECT x.name, x.value, IF(x.bad, x.message, 'OK') AS verdict FROM (
      SELECT '버퍼 풀 적중률 %' AS name, ROUND(100 * (1 - ufn_perf_status('Innodb_buffer_pool_reads') / NULLIF(ufn_perf_status('Innodb_buffer_pool_read_requests'), 0)), 2) AS value, 100 * ufn_perf_status('Innodb_buffer_pool_reads') > ufn_perf_status('Innodb_buffer_pool_read_requests') AS bad, '99% 미만 - usp_perf_memory' AS message
      UNION ALL SELECT '지금 행 잠금 대기', ufn_perf_status('Innodb_row_lock_current_waits'), ufn_perf_status('Innodb_row_lock_current_waits') > 0, '블로킹 있음 - usp_perf_locking B'
      UNION ALL SELECT '실행 중 스레드', ufn_perf_status('Threads_running'), ufn_perf_status('Threads_running') > 32, '동시 실행이 많음 - usp_perf_cpu B'
      UNION ALL SELECT '연결 사용률 %', ROUND(100 * ufn_perf_status('Threads_connected') / @@max_connections, 1), ufn_perf_status('Threads_connected') > @@max_connections * 0.8, '연결 한도에 가까움 - usp_perf_session C') AS x;
  END IF;
  DROP TEMPORARY TABLE IF EXISTS tmp_perf_s1, tmp_perf_w1, tmp_perf_d1, tmp_perf_t1;
  END;
END//

DELIMITER ;
