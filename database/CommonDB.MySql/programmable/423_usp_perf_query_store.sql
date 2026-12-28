-- [Performance] 문장 통계 분석 (Query Store 자리)   (SQL Server: dbo.uspPerfQueryStore)
--   performance_schema 의 문장 요약을 쓴다. 시간대별 이력과 저장된 계획이 없다 → 기간 비교는 usp_perf_snapshot_delta, 계획은 [10] 의 EXPLAIN 명령.
--   섹션 5(강제 계획) · 8 · 9 · 12 는 해당하는 기능이 없다.
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_query_store('ALL', NULL, NULL, NULL, NULL, NULL, NULL);
DROP PROCEDURE IF EXISTS usp_perf_query_store;

DELIMITER //
CREATE PROCEDURE usp_perf_query_store(
  IN p_section      VARCHAR(100),   -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_top_n        INT,            -- [3][4][6] 상위 N (NULL = 20)
  IN p_slowdown_x   DECIMAL(6,2),   -- [4] 최대가 평균의 몇 배 이상 (NULL = 2)
  IN p_min_avg_ms   DECIMAL(10,2),  -- [4] 최대 시간이 이보다 짧은 문장은 제외 (NULL = 50)
  IN p_min_execs    INT,            -- [4] 최소 실행 수 (NULL = 10)
  IN p_object_name  VARCHAR(128),   -- [7] 문장에 이 이름이 들어간 것
  IN p_digest       VARCHAR(64)     -- [10] DIGEST
)
BEGIN
  DECLARE v_top  INT DEFAULT COALESCE(p_top_n, 20);
  BEGIN
  DECLARE v_error  TEXT;
  DECLARE CONTINUE HANDLER FOR SQLEXCEPTION
  BEGIN
    GET DIAGNOSTICS CONDITION 1 v_error = MESSAGE_TEXT;
    SELECT v_error AS error;
  END;

  IF ufn_perf_section_enabled(p_section, '1') THEN
    SELECT '1' AS section, '상태 / 설정' AS title;
    SELECT v.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value FROM performance_schema.global_variables AS v WHERE v.VARIABLE_NAME IN ('performance_schema', 'performance_schema_digests_size', 'performance_schema_max_digest_length', 'max_digest_length', 'performance_schema_max_sql_text_length', 'slow_query_log', 'long_query_time', 'log_queries_not_using_indexes') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, '2') THEN
    SELECT '2' AS section, '권장 설정 (실행하지 않음)' AS title;
    SELECT '[mysqld] performance_schema = ON' AS setting, '재시작 필요' AS note UNION ALL SELECT '[mysqld] performance_schema_digests_size = 10000', '재시작 필요' UNION ALL SELECT 'SET GLOBAL slow_query_log = ON', '느린 쿼리를 파일에 남긴다' UNION ALL SELECT 'SET GLOBAL long_query_time = 1', '초';
  END IF;
  IF ufn_perf_section_enabled(p_section, '3') THEN
    SELECT '3' AS section, '상위 소비 (총 실행 시간 순)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.DIGEST AS digest, d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, ROUND(d.SUM_TIMER_WAIT / 1e9, 1) AS total_ms, ROUND(d.AVG_TIMER_WAIT / 1e9, 2) AS avg_ms, ROUND(d.MAX_TIMER_WAIT / 1e9, 1) AS max_ms, d.SUM_ROWS_EXAMINED AS rows_examined, d.LAST_SEEN AS last_seen, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d ORDER BY d.SUM_TIMER_WAIT DESC LIMIT v_top;
  END IF;
  IF ufn_perf_section_enabled(p_section, '4') THEN
    SELECT '4' AS section, '평균보다 크게 느려진 적이 있는 문장' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.DIGEST AS digest, d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, ROUND(d.AVG_TIMER_WAIT / 1e9, 2) AS avg_ms, ROUND(d.MAX_TIMER_WAIT / 1e9, 1) AS max_ms, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.COUNT_STAR >= COALESCE(p_min_execs, 10) AND d.MAX_TIMER_WAIT / 1e9 >= COALESCE(p_min_avg_ms, 50) AND d.MAX_TIMER_WAIT >= d.AVG_TIMER_WAIT * COALESCE(p_slowdown_x, 2) ORDER BY d.MAX_TIMER_WAIT / NULLIF(d.AVG_TIMER_WAIT, 0) DESC LIMIT v_top;
  END IF;
  IF ufn_perf_section_enabled(p_section, '6') THEN
    SELECT '6' AS section, '많이 읽는 문장' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.DIGEST AS digest, d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, d.SUM_ROWS_EXAMINED AS rows_examined, d.SUM_CREATED_TMP_DISK_TABLES AS tmp_disk_tables, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d ORDER BY d.SUM_ROWS_EXAMINED DESC LIMIT v_top;
  END IF;
  IF ufn_perf_section_enabled(p_section, '7') THEN
    SELECT '7' AS section, '문자열로 찾기' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.DIGEST AS digest, d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, ROUND(d.AVG_TIMER_WAIT / 1e9, 2) AS avg_ms, LEFT(d.DIGEST_TEXT, 1000) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE p_object_name IS NOT NULL AND LOCATE(LOWER(p_object_name), LOWER(d.DIGEST_TEXT)) > 0 ORDER BY d.SUM_TIMER_WAIT DESC LIMIT 50;
  END IF;
  IF ufn_perf_section_enabled(p_section, '10') THEN
    SELECT '10' AS section, '문장 하나 상세 (p_digest)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.DIGEST AS digest, d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, ROUND(d.QUANTILE_95 / 1e9, 2) AS p95_ms, ROUND(d.QUANTILE_99 / 1e9, 2) AS p99_ms, d.FIRST_SEEN AS first_seen, d.LAST_SEEN AS last_seen, d.DIGEST_TEXT AS query, CONCAT('USE `', d.SCHEMA_NAME, '`; EXPLAIN FORMAT=TREE ', d.QUERY_SAMPLE_TEXT) AS explain_command FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.DIGEST = p_digest;
  END IF;
  IF ufn_perf_section_enabled(p_section, '11') THEN
    SELECT '11' AS section, 'DB별 문장 수' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, COUNT(*) AS digests, SUM(d.COUNT_STAR) AS execs FROM performance_schema.events_statements_summary_by_digest AS d GROUP BY d.SCHEMA_NAME ORDER BY 2 DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, '13') THEN
    SELECT '13' AS section, '관리 명령 (실행하지 않음)' AS title;
    SELECT 'CALL usp_maint_query_store(0, TRUE)' AS command, '문장 통계를 모두 비운다' AS note UNION ALL SELECT 'SHOW GLOBAL VARIABLES LIKE ''slow_query_log_file''', '느린 쿼리 로그 파일 위치';
  END IF;
  END;
END//

DELIMITER ;