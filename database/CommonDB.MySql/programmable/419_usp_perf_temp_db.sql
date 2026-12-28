-- [Performance] 임시 테이블 / 임시 공간   (SQL Server: dbo.uspPerfTempDb)
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_temp_db('ALL', NULL);
DROP PROCEDURE IF EXISTS usp_perf_temp_db;

DELIMITER //
CREATE PROCEDURE usp_perf_temp_db(
  IN p_section        VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_module_filter  VARCHAR(128)   -- [D6] 프로시저 이름 LIKE 패턴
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
    SELECT 'A' AS section, '임시 테이블 카운터 (누적)' AS title;
    SELECT ufn_perf_status('Created_tmp_tables') AS tmp_tables, ufn_perf_status('Created_tmp_disk_tables') AS tmp_disk_tables, ufn_perf_status('Created_tmp_files') AS tmp_files, ufn_perf_status('Sort_merge_passes') AS sort_merge_passes;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, '임시 테이블스페이스' AS title;
    SELECT s.ID AS session_id, s.SPACE AS space, s.PATH AS path, ROUND(s.SIZE / 1048576, 2) AS mb, s.STATE AS state, s.PURPOSE AS purpose FROM information_schema.INNODB_SESSION_TEMP_TABLESPACES AS s WHERE s.STATE = 'ACTIVE' ORDER BY s.SIZE DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '임시 영역 메모리' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT m.EVENT_NAME AS name, ROUND(m.CURRENT_NUMBER_OF_BYTES_USED / 1048576, 2) AS current_mb, ROUND(m.HIGH_NUMBER_OF_BYTES_USED / 1048576, 2) AS high_mb FROM performance_schema.memory_summary_global_by_event_name AS m WHERE m.EVENT_NAME LIKE 'memory/temptable/%' OR m.EVENT_NAME LIKE '%Filesort%' OR m.EVENT_NAME LIKE '%HP_%';
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, '관련 설정' AS title;
    SELECT v.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value FROM performance_schema.global_variables AS v WHERE v.VARIABLE_NAME IN ('tmp_table_size', 'max_heap_table_size', 'temptable_max_ram', 'temptable_max_mmap', 'temptable_use_mmap', 'sort_buffer_size', 'tmpdir', 'max_tmp_session_space_usage', 'max_tmp_total_space_usage') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 1초 이상 도는 요청' AS title;
    SELECT p.ID AS id, p.USER AS user, p.DB AS db, p.TIME AS seconds, p.STATE AS state, LEFT(p.INFO, 500) AS query FROM performance_schema.processlist AS p WHERE p.COMMAND NOT IN ('Sleep', 'Daemon', 'Binlog Dump') AND p.TIME >= 1 AND p.ID <> CONNECTION_ID() ORDER BY p.TIME DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 디스크 임시 테이블을 쓰는 문장' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, d.SUM_CREATED_TMP_DISK_TABLES AS tmp_disk_tables, d.SUM_CREATED_TMP_TABLES AS tmp_tables, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.SUM_CREATED_TMP_DISK_TABLES > 0 ORDER BY d.SUM_CREATED_TMP_DISK_TABLES DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 지금 있는 사용자 임시 테이블' AS title;
    SELECT t.TABLE_ID AS table_id, t.NAME AS name, t.N_COLS AS columns, t.SPACE AS space FROM information_schema.INNODB_TEMP_TABLE_INFO AS t;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D6') THEN
    SELECT 'D6' AS section, 'DRILL: 임시 테이블을 만드는 프로시저 (현재 DB)' AS title;
    SELECT r.ROUTINE_NAME AS name, r.ROUTINE_TYPE AS routine_type FROM information_schema.ROUTINES AS r WHERE r.ROUTINE_SCHEMA = DATABASE() AND r.ROUTINE_DEFINITION REGEXP 'create[[:space:]]+temporary[[:space:]]+table' AND (p_module_filter IS NULL OR r.ROUTINE_NAME LIKE p_module_filter) ORDER BY 1;
  END IF;
  END;
END//

DELIMITER ;