-- [Performance] 대기   (SQL Server: dbo.uspPerfWaits)
--   대기 이벤트는 기본으로 대부분 꺼져 있다 (setup_instruments / setup_consumers). 꺼져 있어도 행 잠금과 상태별 세션 수는 나온다.
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_waits('ALL', NULL, NULL, NULL);
DROP PROCEDURE IF EXISTS usp_perf_waits;

DELIMITER //
CREATE PROCEDURE usp_perf_waits(
  IN p_section         VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_sample_seconds  INT,           -- [B] 표본 길이 (1~3600 초, NULL = 5)
  IN p_target_wait     VARCHAR(128),  -- [D1] 대기 이름 LIKE 패턴 (NULL = 전부)
  IN p_proc_filter     VARCHAR(128)   -- [D3] 문장에 들어 있는 이름 LIKE 패턴
)
BEGIN
  DECLARE v_sec    INT DEFAULT COALESCE(p_sample_seconds, 5);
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

  IF ufn_perf_section_enabled(p_section, 'A') THEN
    SELECT 'A' AS section, '누적 대기 상위 20 (무해한 대기 제외)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT w.EVENT_NAME AS wait_name, w.COUNT_STAR AS waits, ROUND(w.SUM_TIMER_WAIT / 1e12, 2) AS total_sec, ROUND(w.AVG_TIMER_WAIT / 1e9, 4) AS avg_ms, ROUND(w.MAX_TIMER_WAIT / 1e9, 1) AS max_ms FROM performance_schema.events_waits_summary_global_by_event_name AS w WHERE w.COUNT_STAR > 0 AND NOT ufn_perf_ignored_wait_types(w.EVENT_NAME) ORDER BY w.SUM_TIMER_WAIT DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, '구간 표본: 행 잠금 · 로그 대기' AS title;
    DROP TEMPORARY TABLE IF EXISTS tmp_perf_wait;
    CREATE TEMPORARY TABLE tmp_perf_wait AS SELECT s.VARIABLE_NAME AS name, CAST(s.VARIABLE_VALUE AS DECIMAL(30,0)) AS v FROM performance_schema.global_status AS s WHERE s.VARIABLE_NAME IN ('Innodb_row_lock_waits', 'Innodb_row_lock_time', 'Innodb_log_waits', 'Innodb_buffer_pool_wait_free', 'Table_locks_waited', 'Innodb_data_fsyncs');
    SET v_dummy = SLEEP(v_sec);
    SELECT b.name, CAST(s.VARIABLE_VALUE AS DECIMAL(30,0)) - b.v AS delta, ROUND((CAST(s.VARIABLE_VALUE AS DECIMAL(30,0)) - b.v) / v_sec, 2) AS per_sec FROM tmp_perf_wait AS b JOIN performance_schema.global_status AS s ON s.VARIABLE_NAME = b.name ORDER BY 1;
    DROP TEMPORARY TABLE tmp_perf_wait;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '세션 상태별 수 (지금)' AS title;
    SELECT p.COMMAND AS command, p.STATE AS state, COUNT(*) AS sessions, MAX(p.TIME) AS max_seconds FROM performance_schema.processlist AS p GROUP BY p.COMMAND, p.STATE ORDER BY 3 DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D') THEN
    SELECT 'D' AS section, '사용자 · 호스트별 실행 중 세션' AS title;
    SELECT p.USER AS user, SUBSTRING_INDEX(p.HOST, ':', 1) AS host, COUNT(*) AS sessions, SUM(p.COMMAND <> 'Sleep') AS active FROM performance_schema.processlist AS p GROUP BY p.USER, SUBSTRING_INDEX(p.HOST, ':', 1) ORDER BY 4 DESC, 3 DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 지금 기다리는 스레드' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT t.PROCESSLIST_ID AS id, t.PROCESSLIST_USER AS user, w.EVENT_NAME AS wait_name, ROUND(w.TIMER_WAIT / 1e9, 2) AS ms, w.OBJECT_SCHEMA AS db, w.OBJECT_NAME AS object_name, LEFT(t.PROCESSLIST_INFO, 300) AS query FROM performance_schema.events_waits_current AS w JOIN performance_schema.threads AS t ON t.THREAD_ID = w.THREAD_ID WHERE w.END_EVENT_ID IS NULL AND NOT ufn_perf_ignored_wait_types(w.EVENT_NAME) AND (p_target_wait IS NULL OR w.EVENT_NAME LIKE p_target_wait) ORDER BY w.TIMER_WAIT DESC LIMIT 50;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 대기 종류 요약' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT SUBSTRING_INDEX(w.EVENT_NAME, '/', 3) AS wait_class, SUM(w.COUNT_STAR) AS waits, ROUND(SUM(w.SUM_TIMER_WAIT) / 1e12, 2) AS total_sec FROM performance_schema.events_waits_summary_global_by_event_name AS w WHERE w.COUNT_STAR > 0 GROUP BY SUBSTRING_INDEX(w.EVENT_NAME, '/', 3) ORDER BY 3 DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 특정 이름이 들어간 문장을 실행하는 세션' AS title;
    SELECT p.ID AS id, p.USER AS user, p.DB AS db, p.TIME AS seconds, p.STATE AS state, LEFT(p.INFO, 500) AS query FROM performance_schema.processlist AS p WHERE p.INFO IS NOT NULL AND p.ID <> CONNECTION_ID() AND (p_proc_filter IS NULL OR p.INFO LIKE CONCAT('%', p_proc_filter, '%')) ORDER BY p.TIME DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D4') THEN
    SELECT 'D4' AS section, 'DRILL: 대기 해석 사전' AS title;
    SELECT 'wait/io/table/sql/handler' AS wait_name, '테이블에서 행을 읽고 쓰는 시간 (대부분의 실행 시간)' AS meaning, '많이 읽는 문장 (usp_perf_io D1)' AS look_at
    UNION ALL SELECT 'wait/io/file/innodb/innodb_data_file', '데이터 파일 읽기 · 쓰기', '버퍼 풀 적중률 (usp_perf_memory B)'
    UNION ALL SELECT 'wait/io/file/innodb/innodb_log_file', 'redo log 쓰기 (커밋)', '커밋 횟수 · 디스크 (usp_perf_transaction_log D)'
    UNION ALL SELECT 'wait/io/file/sql/binlog', 'binlog 쓰기', 'sync_binlog, 디스크'
    UNION ALL SELECT 'wait/lock/metadata/sql/mdl', '메타데이터 잠금 (ALTER 와 긴 트랜잭션)', 'usp_perf_locking C'
    UNION ALL SELECT 'wait/synch/mutex/innodb/%', 'InnoDB 내부 경합', '동시 실행 수, 버퍼 풀 인스턴스';
  END IF;
  END;
END//

DELIMITER ;