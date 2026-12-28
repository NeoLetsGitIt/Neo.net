-- [Model] 서버의 두 폴더에 있는 같은 이름의 명세 파일 비교   (SQL Server: dbo.uspCheckSchemaEqualityBetweenTwoDirectories)
--   폴더 목록을 읽는 기능이 없어서 비교할 이름을 p_catalogs(쉼표 목록)로 받는다. NULL = 이 서버의 DB 이름 전부.
--   mismatch_count = NULL 이면 한쪽 파일을 읽지 못한 것이다.
DROP PROCEDURE IF EXISTS usp_check_schema_equality_between_two_directories;

DELIMITER //
CREATE PROCEDURE usp_check_schema_equality_between_two_directories(
  IN p_source_directory_name    VARCHAR(300),
  IN p_target_directory_name    VARCHAR(300),
  IN p_path_of_two_directories  VARCHAR(1000),
  IN p_catalogs                 TEXT
)
BEGIN
  DECLARE v_rest  TEXT DEFAULT p_catalogs;
  DECLARE v_db    VARCHAR(64);
  DECLARE v_source, v_target  LONGTEXT;

  DROP TEMPORARY TABLE IF EXISTS tmp_model_result;
  CREATE TEMPORARY TABLE tmp_model_result (catalog_name VARCHAR(64) NOT NULL PRIMARY KEY, mismatch_count BIGINT) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_bin;
  IF p_catalogs IS NULL THEN
    INSERT INTO tmp_model_result (catalog_name) SELECT s.SCHEMA_NAME FROM information_schema.SCHEMATA AS s WHERE s.SCHEMA_NAME NOT IN ('information_schema', 'performance_schema', 'mysql', 'sys');
  END IF;
  WHILE COALESCE(v_rest, '') <> '' DO
    INSERT IGNORE INTO tmp_model_result (catalog_name) VALUES (TRIM(SUBSTRING_INDEX(v_rest, ',', 1)));
    SET v_rest = IF(LOCATE(',', v_rest) > 0, SUBSTRING(v_rest, LOCATE(',', v_rest) + 1), '');
  END WHILE;

  SELECT MIN(r.catalog_name) INTO v_db FROM tmp_model_result AS r;
  WHILE v_db IS NOT NULL DO
    CALL usp_get_json_from_file(CONCAT(p_source_directory_name, '/', v_db, '.json'), p_path_of_two_directories, v_source);
    CALL usp_get_json_from_file(CONCAT(p_target_directory_name, '/', v_db, '.json'), p_path_of_two_directories, v_target);
    IF v_source IS NOT NULL AND v_target IS NOT NULL THEN
      CALL usp_schema_diff(v_source, v_target, NULL);
      UPDATE tmp_model_result SET mismatch_count = (SELECT COUNT(DISTINCT d.object_type, d.object_name) FROM tmp_model_difference AS d) WHERE catalog_name = v_db;
    END IF;
    SELECT MIN(r.catalog_name) INTO v_db FROM tmp_model_result AS r WHERE r.catalog_name > v_db;
  END WHILE;
  SELECT r.* FROM tmp_model_result AS r ORDER BY r.catalog_name;
END//

DELIMITER ;