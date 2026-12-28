-- [Performance] 통계   (SQL Server: dbo.uspPerfStatistics)
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_statistics('ALL', NULL, NULL);
DROP PROCEDURE IF EXISTS usp_perf_statistics;

DELIMITER //
CREATE PROCEDURE usp_perf_statistics(
  IN p_section       VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_table_filter  VARCHAR(200),  -- [A][C] 'db.table' LIKE 패턴 (NULL = 현재 DB)
  IN p_tbl           VARCHAR(64)    -- [D1] 테이블 (현재 DB). NULL = 전부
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
    SELECT 'A' AS section, '통계 최신성' AS title;
    SELECT s.database_name AS db, s.table_name AS table_name, s.n_rows, s.last_update, s.clustered_index_size AS clustered_pages, s.sum_of_other_index_sizes AS other_pages FROM mysql.innodb_table_stats AS s WHERE CONCAT(s.database_name, '.', s.table_name) LIKE v_filter ORDER BY s.last_update LIMIT 50;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, '자동 통계 설정' AS title;
    SELECT v.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value FROM performance_schema.global_variables AS v WHERE v.VARIABLE_NAME LIKE 'innodb_stats%' OR v.VARIABLE_NAME IN ('use_stat_tables', 'information_schema_stats_expiry', 'optimizer_use_condition_selectivity') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '마지막 계산 뒤 바뀐 행' AS title;
    SELECT m.NAME AS name, m.NUM_ROWS AS n_rows, m.MODIFIED_COUNTER AS modified, ROUND(100 * m.MODIFIED_COUNTER / NULLIF(m.NUM_ROWS, 0), 1) AS modified_pct FROM information_schema.INNODB_TABLESTATS AS m WHERE REPLACE(m.NAME, '/', '.') LIKE v_filter ORDER BY m.MODIFIED_COUNTER DESC LIMIT 30;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D') THEN
    SELECT 'D' AS section, '테이블마다 따로 정한 통계 옵션' AS title;
    SELECT t.TABLE_SCHEMA AS db, t.TABLE_NAME AS table_name, t.CREATE_OPTIONS AS options FROM information_schema.TABLES AS t WHERE t.CREATE_OPTIONS LIKE '%stats%';
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 컬럼 히스토그램 (현재 DB)' AS title;
    SELECT c.TABLE_NAME AS table_name, c.COLUMN_NAME AS column_name, JSON_UNQUOTE(JSON_EXTRACT(c.HISTOGRAM, '$."histogram-type"')) AS histogram_type, JSON_EXTRACT(c.HISTOGRAM, '$."null-values"') AS null_values, JSON_LENGTH(c.HISTOGRAM, '$.buckets') AS buckets, JSON_UNQUOTE(JSON_EXTRACT(c.HISTOGRAM, '$."last-updated"')) AS last_updated FROM information_schema.COLUMN_STATISTICS AS c WHERE c.SCHEMA_NAME = DATABASE() AND (p_tbl IS NULL OR c.TABLE_NAME = p_tbl);
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 인덱스별 선택도 (현재 DB)' AS title;
    SELECT s.TABLE_NAME AS table_name, s.INDEX_NAME AS index_name, s.SEQ_IN_INDEX AS seq, s.COLUMN_NAME AS column_name, s.CARDINALITY AS cardinality, t.TABLE_ROWS AS approx_rows, ROUND(s.CARDINALITY / NULLIF(t.TABLE_ROWS, 0), 4) AS selectivity FROM information_schema.STATISTICS AS s JOIN information_schema.TABLES AS t ON t.TABLE_SCHEMA = s.TABLE_SCHEMA AND t.TABLE_NAME = s.TABLE_NAME WHERE s.TABLE_SCHEMA = DATABASE() AND (p_tbl IS NULL OR s.TABLE_NAME = p_tbl) ORDER BY 1, 2, 3;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D4') THEN
    SELECT 'D4' AS section, 'DRILL: 통계 갱신 스크립트 (출력 전용)' AS title;
    SELECT CONCAT('ANALYZE TABLE `', REPLACE(t.TABLE_SCHEMA, '`', '``'), '`.`', REPLACE(t.TABLE_NAME, '`', '``'), '`;') AS command FROM information_schema.TABLES AS t WHERE t.TABLE_TYPE = 'BASE TABLE' AND CONCAT(t.TABLE_SCHEMA, '.', t.TABLE_NAME) LIKE v_filter ORDER BY 1;
  END IF;
  END;
END//

DELIMITER ;