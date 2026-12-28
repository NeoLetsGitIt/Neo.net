-- [Performance] 문장 / 프로시저 통계   (SQL Server: dbo.uspPerfQueryPlan)
--   실행 계획은 저장되지 않는다. 문장을 찾은 뒤 EXPLAIN 으로 본다 (usp_perf_query_store 의 [10]).
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_query_plan('ALL', NULL);
DROP PROCEDURE IF EXISTS usp_perf_query_plan;

DELIMITER //
CREATE PROCEDURE usp_perf_query_plan(
  IN p_section        VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_module_filter  VARCHAR(128)   -- [D7] 프로시저 이름 LIKE 패턴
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
    SELECT 'A' AS section, '프로시저 실행 통계 상위 30' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT p.OBJECT_SCHEMA AS db, p.OBJECT_NAME AS name, p.OBJECT_TYPE AS object_type, p.COUNT_STAR AS execs, ROUND(p.SUM_TIMER_WAIT / 1e9, 1) AS total_ms, ROUND(p.AVG_TIMER_WAIT / 1e9, 2) AS avg_ms, ROUND(p.MAX_TIMER_WAIT / 1e9, 1) AS max_ms, p.SUM_ROWS_EXAMINED AS rows_examined FROM performance_schema.events_statements_summary_by_program AS p WHERE p.OBJECT_SCHEMA NOT IN ('mysql', 'sys') ORDER BY p.SUM_TIMER_WAIT DESC LIMIT 30;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B-1' AS section, '총 실행 시간 상위 20' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.DIGEST AS digest, d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, ROUND(d.SUM_TIMER_WAIT / 1e9, 1) AS total_ms, ROUND(d.AVG_TIMER_WAIT / 1e9, 2) AS avg_ms, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d ORDER BY d.SUM_TIMER_WAIT DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B-2' AS section, '호출당 시간 상위 20 (100회 이상)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.DIGEST AS digest, d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, ROUND(d.AVG_TIMER_WAIT / 1e9, 2) AS avg_ms, ROUND(d.MAX_TIMER_WAIT / 1e9, 1) AS max_ms, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.COUNT_STAR >= 100 ORDER BY d.AVG_TIMER_WAIT DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B-3' AS section, '실행 횟수 상위 20' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.DIGEST AS digest, d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, ROUND(d.SUM_TIMER_WAIT / 1e9, 1) AS total_ms, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d ORDER BY d.COUNT_STAR DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B-4' AS section, '바꾼 행 상위 20' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.DIGEST AS digest, d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, d.SUM_ROWS_AFFECTED AS rows_affected, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.SUM_ROWS_AFFECTED > 0 ORDER BY d.SUM_ROWS_AFFECTED DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '문장 통계 요약' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT COUNT(*) AS digests, @@performance_schema_digests_size AS digests_max, SUM(d.COUNT_STAR = 1) AS executed_once, SUM(d.COUNT_STAR) AS execs, ufn_perf_status('Performance_schema_digest_lost') AS digest_lost FROM performance_schema.events_statements_summary_by_digest AS d;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, '처리량 카운터 (누적)' AS title;
    SELECT s.VARIABLE_NAME AS name, s.VARIABLE_VALUE AS total, ROUND(s.VARIABLE_VALUE / GREATEST(ufn_perf_status('Uptime'), 1), 2) AS per_sec FROM (SELECT g.VARIABLE_NAME, g.VARIABLE_VALUE FROM performance_schema.global_status AS g
    UNION ALL SELECT CONCAT('Com_', CASE e.EVENT_NAME WHEN 'statement/com/Prepare' THEN 'stmt_prepare' WHEN 'statement/com/Execute' THEN 'stmt_execute' ELSE SUBSTRING(e.EVENT_NAME, 15) END), e.COUNT_STAR
    FROM performance_schema.events_statements_summary_global_by_event_name AS e WHERE e.EVENT_NAME LIKE 'statement/sql/%' OR e.EVENT_NAME IN ('statement/com/Prepare', 'statement/com/Execute')) AS s WHERE s.VARIABLE_NAME IN ('Questions', 'Com_select', 'Com_insert', 'Com_update', 'Com_delete', 'Com_replace', 'Com_call_procedure', 'Com_commit', 'Com_rollback', 'Select_scan', 'Select_full_join', 'Sort_merge_passes', 'Slow_queries') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 인덱스를 쓰지 않은 문장 상위 25' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, d.SUM_NO_INDEX_USED AS no_index, d.SUM_NO_GOOD_INDEX_USED AS no_good_index, d.SUM_SELECT_SCAN AS scans, d.SUM_SELECT_FULL_JOIN AS full_joins, d.SUM_ROWS_EXAMINED AS rows_examined, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.SUM_NO_INDEX_USED > 0 OR d.SUM_SELECT_FULL_JOIN > 0 ORDER BY d.SUM_ROWS_EXAMINED DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 경고 신호 (디스크 임시 테이블 · 정렬 병합 · 오류)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, d.SUM_CREATED_TMP_DISK_TABLES AS tmp_disk_tables, d.SUM_SORT_MERGE_PASSES AS sort_merge_passes, d.SUM_ERRORS AS errors, d.SUM_WARNINGS AS warnings, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.SUM_CREATED_TMP_DISK_TABLES + d.SUM_SORT_MERGE_PASSES + d.SUM_ERRORS + d.SUM_WARNINGS > 0 ORDER BY 3 DESC, 5 DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 시간 편차가 큰 문장' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, ROUND(d.AVG_TIMER_WAIT / 1e9, 2) AS avg_ms, ROUND(d.MAX_TIMER_WAIT / 1e9, 1) AS max_ms, ROUND(d.MAX_TIMER_WAIT / NULLIF(d.AVG_TIMER_WAIT, 0), 1) AS max_over_avg, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.COUNT_STAR >= 10 AND d.MAX_TIMER_WAIT > 50e9 ORDER BY 5 DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D5') THEN
    SELECT 'D5' AS section, 'DRILL: 여러 DB 에서 도는 같은 문장' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.DIGEST AS digest, COUNT(*) AS dbs, SUM(d.COUNT_STAR) AS execs, LEFT(MIN(d.DIGEST_TEXT), 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.DIGEST IS NOT NULL GROUP BY d.DIGEST HAVING COUNT(*) > 1 ORDER BY 3 DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D6') THEN
    SELECT 'D6' AS section, 'DRILL: 계획에 영향을 주는 설정' AS title;
    SELECT v.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value FROM performance_schema.global_variables AS v WHERE v.VARIABLE_NAME IN ('optimizer_switch', 'optimizer_search_depth', 'optimizer_prune_level', 'eq_range_index_dive_limit', 'innodb_stats_persistent_sample_pages', 'range_optimizer_max_mem_size', 'use_stat_tables', 'histogram_generation_max_mem_size') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D7') THEN
    SELECT 'D7' AS section, 'DRILL: 프로시저 안티패턴 정적 탐지 (현재 DB)' AS title;
    SELECT r.ROUTINE_NAME AS name, r.ROUTINE_TYPE AS routine_type, CONCAT_WS(', ', IF(r.ROUTINE_DEFINITION REGEXP 'select[[:space:]]+[*]', 'SELECT *', NULL), IF(r.ROUTINE_DEFINITION REGEXP 'declare[[:space:]]+[a-z0-9_]+[[:space:]]+cursor', 'CURSOR', NULL),
             IF(r.ROUTINE_DEFINITION REGEXP 'like[[:space:]]+''%', 'LIKE ''%...', NULL), IF(r.ROUTINE_DEFINITION REGEXP 'order[[:space:]]+by[[:space:]]+rand', 'ORDER BY RAND()', NULL), IF(r.ROUTINE_DEFINITION REGEXP 'prepare[[:space:]]+[a-z0-9_]+[[:space:]]+from', '동적 SQL', NULL)) AS patterns
    FROM   information_schema.ROUTINES AS r WHERE r.ROUTINE_SCHEMA = DATABASE() AND (p_module_filter IS NULL OR r.ROUTINE_NAME LIKE p_module_filter)
    HAVING patterns <> '' ORDER BY 1;
  END IF;
  END;
END//

DELIMITER ;