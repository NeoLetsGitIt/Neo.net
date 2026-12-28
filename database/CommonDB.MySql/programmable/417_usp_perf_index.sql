-- [Performance] 인덱스 / 테이블 접근   (SQL Server: dbo.uspPerfIndex)
--   사용 횟수는 서버를 켠 뒤의 값이다.
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_index('ALL', NULL, NULL, NULL, NULL);
DROP PROCEDURE IF EXISTS usp_perf_index;

DELIMITER //
CREATE PROCEDURE usp_perf_index(
  IN p_section       VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_min_activity  BIGINT,        -- [B] 이 횟수 미만의 인덱스는 제외 (NULL = 0)
  IN p_table_filter  VARCHAR(200),  -- [A][B][F] 'db.table' LIKE 패턴 (NULL = 현재 DB)
  IN p_index_name    VARCHAR(64),   -- [D5] 대상 인덱스 (현재 DB)
  IN p_table         VARCHAR(64)    -- [D6] 대상 테이블 (현재 DB)
)
BEGIN
  DECLARE v_filter  VARCHAR(200) DEFAULT COALESCE(p_table_filter, CONCAT(DATABASE(), '.%'));
  BEGIN
  DECLARE v_error  TEXT;
  DECLARE CONTINUE HANDLER FOR SQLEXCEPTION
  BEGIN
    GET DIAGNOSTICS CONDITION 1 v_error = MESSAGE_TEXT;
    SELECT v_error AS error;
  END;

  IF ufn_perf_section_enabled(p_section, 'A') THEN
    SELECT 'A' AS section, '테이블 크기 상위 30' AS title;
    SELECT t.TABLE_SCHEMA AS db, t.TABLE_NAME AS table_name, t.TABLE_ROWS AS approx_rows, ROUND(t.DATA_LENGTH / 1048576, 1) AS data_mb, ROUND(t.INDEX_LENGTH / 1048576, 1) AS index_mb, ROUND(t.DATA_FREE / 1048576, 1) AS free_mb, t.ROW_FORMAT AS row_format FROM information_schema.TABLES AS t WHERE t.TABLE_TYPE = 'BASE TABLE' AND CONCAT(t.TABLE_SCHEMA, '.', t.TABLE_NAME) LIKE v_filter ORDER BY t.DATA_LENGTH + t.INDEX_LENGTH DESC LIMIT 30;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, '인덱스 정의 / 사용' AS title;
    SELECT s.TABLE_SCHEMA AS db, s.TABLE_NAME AS table_name, s.INDEX_NAME AS index_name, MAX(1 - s.NON_UNIQUE) AS is_unique, GROUP_CONCAT(CONCAT(COALESCE(s.COLUMN_NAME, '(식)'), IF(s.COLLATION = 'D', ' DESC', '')) ORDER BY s.SEQ_IN_INDEX SEPARATOR ', ') AS columns, MAX(s.CARDINALITY) AS cardinality, MAX(u.COUNT_READ) AS read_count, MAX(u.COUNT_WRITE) AS write_count
    FROM   information_schema.STATISTICS AS s
    LEFT   JOIN performance_schema.table_io_waits_summary_by_index_usage AS u ON u.OBJECT_SCHEMA = s.TABLE_SCHEMA AND u.OBJECT_NAME = s.TABLE_NAME AND u.INDEX_NAME = s.INDEX_NAME
    WHERE  CONCAT(s.TABLE_SCHEMA, '.', s.TABLE_NAME) LIKE v_filter
    GROUP  BY s.TABLE_SCHEMA, s.TABLE_NAME, s.INDEX_NAME HAVING COALESCE(read_count, 0) >= COALESCE(p_min_activity, 0) ORDER BY 1, 2, 3;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '인덱스 I/O (상위 25)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT u.OBJECT_SCHEMA AS db, u.OBJECT_NAME AS table_name, COALESCE(u.INDEX_NAME, '(인덱스 없이)') AS index_name, u.COUNT_READ AS read_count, u.COUNT_WRITE AS write_count, ROUND(u.SUM_TIMER_WAIT / 1e9, 1) AS total_ms FROM performance_schema.table_io_waits_summary_by_index_usage AS u WHERE u.COUNT_STAR > 0 ORDER BY u.SUM_TIMER_WAIT DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D') THEN
    SELECT 'D-1' AS section, '안 쓰는 인덱스 (PK · UNIQUE 제외)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT u.object_schema AS db, u.object_name AS table_name, u.index_name FROM sys.schema_unused_indexes AS u WHERE CONCAT(u.object_schema, '.', u.object_name) LIKE v_filter;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D') THEN
    SELECT 'D-2' AS section, '중복 / 포함관계 인덱스' AS title;
    SELECT r.table_schema AS db, r.table_name, r.redundant_index_name, r.redundant_index_columns, r.dominant_index_name, r.dominant_index_columns, r.sql_drop_index FROM sys.schema_redundant_indexes AS r WHERE CONCAT(r.table_schema, '.', r.table_name) LIKE v_filter;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, '전체 스캔이 많은 테이블 (인덱스 후보)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT u.OBJECT_SCHEMA AS db, u.OBJECT_NAME AS table_name, u.COUNT_READ AS rows_scanned, ROUND(u.SUM_TIMER_WAIT / 1e9, 1) AS total_ms FROM performance_schema.table_io_waits_summary_by_index_usage AS u WHERE u.INDEX_NAME IS NULL AND u.COUNT_READ > 1000 AND u.OBJECT_SCHEMA NOT IN ('mysql', 'sys') ORDER BY u.COUNT_READ DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'F') THEN
    SELECT 'F' AS section, '빈 공간이 많은 테이블' AS title;
    SELECT t.TABLE_SCHEMA AS db, t.TABLE_NAME AS table_name, ROUND(t.DATA_FREE / 1048576, 1) AS free_mb, ROUND(100 * t.DATA_FREE / NULLIF(t.DATA_LENGTH + t.INDEX_LENGTH + t.DATA_FREE, 0), 1) AS free_pct FROM information_schema.TABLES AS t WHERE t.TABLE_TYPE = 'BASE TABLE' AND t.DATA_FREE > 0 AND CONCAT(t.TABLE_SCHEMA, '.', t.TABLE_NAME) LIKE v_filter ORDER BY t.DATA_FREE DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 행을 많이 읽는 문장 (스캔 의심)' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, ROUND(d.SUM_ROWS_EXAMINED / d.COUNT_STAR) AS rows_per_exec, d.SUM_NO_INDEX_USED AS no_index, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.SUM_SELECT_SCAN > 0 ORDER BY d.SUM_ROWS_EXAMINED DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: PK 가 없는 테이블' AS title;
    SELECT t.TABLE_SCHEMA AS db, t.TABLE_NAME AS table_name, t.TABLE_ROWS AS approx_rows FROM information_schema.TABLES AS t WHERE t.TABLE_TYPE = 'BASE TABLE' AND t.TABLE_SCHEMA NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema') AND NOT EXISTS (SELECT 1 FROM information_schema.TABLE_CONSTRAINTS AS c WHERE c.TABLE_SCHEMA = t.TABLE_SCHEMA AND c.TABLE_NAME = t.TABLE_NAME AND c.CONSTRAINT_TYPE = 'PRIMARY KEY') ORDER BY 1, 2;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D5') THEN
    SELECT 'D5' AS section, 'DRILL: 인덱스 상세 (지우기 전에 확인)' AS title;
    SELECT s.TABLE_NAME AS table_name, s.INDEX_NAME AS index_name, s.SEQ_IN_INDEX AS seq, s.COLUMN_NAME AS column_name, s.CARDINALITY AS cardinality, s.INDEX_TYPE AS index_type, (SELECT GROUP_CONCAT(k.CONSTRAINT_NAME) FROM information_schema.KEY_COLUMN_USAGE AS k WHERE k.TABLE_SCHEMA = s.TABLE_SCHEMA AND k.TABLE_NAME = s.TABLE_NAME AND k.COLUMN_NAME = s.COLUMN_NAME AND k.REFERENCED_TABLE_NAME IS NOT NULL) AS foreign_keys FROM information_schema.STATISTICS AS s WHERE s.TABLE_SCHEMA = DATABASE() AND s.INDEX_NAME = p_index_name ORDER BY 1, 2, 3;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D6') THEN
    SELECT 'D6' AS section, 'DRILL: 테이블을 참조하는 프로시저 · 뷰 (현재 DB)' AS title;
    SELECT r.ROUTINE_NAME AS name, r.ROUTINE_TYPE AS object_type FROM information_schema.ROUTINES AS r WHERE r.ROUTINE_SCHEMA = DATABASE() AND p_table IS NOT NULL AND LOCATE(LOWER(p_table), LOWER(r.ROUTINE_DEFINITION)) > 0
    UNION ALL SELECT v.TABLE_NAME, 'VIEW' FROM information_schema.VIEWS AS v WHERE v.TABLE_SCHEMA = DATABASE() AND p_table IS NOT NULL AND LOCATE(LOWER(p_table), LOWER(v.VIEW_DEFINITION)) > 0;
  END IF;
  END;
END//

DELIMITER ;