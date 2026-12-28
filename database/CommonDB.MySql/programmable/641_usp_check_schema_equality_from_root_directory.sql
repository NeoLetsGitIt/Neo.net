-- [Model] 서버 폴더의 <DB 이름>.json 과 DB 비교   (SQL Server: dbo.uspCheckSchemaEqualityFromRootDirectory)
--   p_catalogs: 쉼표 목록, NULL = 시스템 DB 를 뺀 전부.   mismatch_count = NULL 이면 파일을 읽지 못한 것이다.
DROP PROCEDURE IF EXISTS usp_check_schema_equality_from_root_directory;

DELIMITER //
CREATE PROCEDURE usp_check_schema_equality_from_root_directory(IN p_file_path VARCHAR(1000), IN p_catalogs TEXT)
BEGIN
  DECLARE v_db  VARCHAR(64);
  DECLARE v_source, v_target  LONGTEXT;

  DROP TEMPORARY TABLE IF EXISTS tmp_model_result;
  CREATE TEMPORARY TABLE tmp_model_result (catalog_name VARCHAR(64) NOT NULL PRIMARY KEY, mismatch_count BIGINT) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_bin;
  INSERT INTO tmp_model_result (catalog_name)
  SELECT s.SCHEMA_NAME FROM information_schema.SCHEMATA AS s
  WHERE  s.SCHEMA_NAME NOT IN ('information_schema', 'performance_schema', 'mysql', 'sys') AND (p_catalogs IS NULL OR FIND_IN_SET(s.SCHEMA_NAME, REPLACE(p_catalogs, ', ', ',')) > 0);

  SELECT MIN(r.catalog_name) INTO v_db FROM tmp_model_result AS r;
  WHILE v_db IS NOT NULL DO
    CALL usp_get_json_from_file(CONCAT(v_db, '.json'), p_file_path, v_source);
    IF v_source IS NOT NULL THEN
      CALL usp_get_schema_from_db(v_db, v_target);
      CALL usp_schema_diff(v_source, v_target, NULL);
      UPDATE tmp_model_result SET mismatch_count = (SELECT COUNT(DISTINCT d.object_type, d.object_name) FROM tmp_model_difference AS d) WHERE catalog_name = v_db;
    END IF;
    SELECT MIN(r.catalog_name) INTO v_db FROM tmp_model_result AS r WHERE r.catalog_name > v_db;
  END WHILE;
  SELECT r.* FROM tmp_model_result AS r ORDER BY r.catalog_name;
END//

DELIMITER ;