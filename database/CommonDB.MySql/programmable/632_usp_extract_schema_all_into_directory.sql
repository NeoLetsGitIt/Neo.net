-- [Model] 여러 DB 의 명세를 한 폴더에 저장   (SQL Server: dbo.uspExtractSchemaAllIntoDirectory)
--   p_catalogs: 쉼표 목록, NULL = 시스템 DB 를 뺀 전부.  DB 마다 한 행. p_execute 는 usp_extract_schema_into_json_file 과 같다.
--   폴더는 만들지 않는다 (usp_create_directory 가 돌려주는 명령으로 미리 만든다).   오류: CF002 잘못된 인자, CF003 맞는 DB 가 없음
DROP PROCEDURE IF EXISTS usp_extract_schema_all_into_directory;

DELIMITER //
CREATE PROCEDURE usp_extract_schema_all_into_directory(
  IN p_file_path  VARCHAR(1000),
  IN p_catalogs   TEXT,
  IN p_execute    BOOLEAN
)
BEGIN
  DECLARE v_path  VARCHAR(1000) DEFAULT TRIM(TRAILING '\\' FROM TRIM(TRAILING '/' FROM TRIM(p_file_path)));
  DECLARE v_db    VARCHAR(64);

  IF COALESCE(v_path, '') = '' OR LOCATE('"', v_path) > 0 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_file_path(따옴표 없이) 가 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;

  DROP TEMPORARY TABLE IF EXISTS tmp_model_file;
  CREATE TEMPORARY TABLE tmp_model_file (catalog_name VARCHAR(64) NOT NULL PRIMARY KEY, executed BOOLEAN NOT NULL DEFAULT FALSE) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_bin;
  INSERT INTO tmp_model_file (catalog_name)
  SELECT s.SCHEMA_NAME FROM information_schema.SCHEMATA AS s
  WHERE  s.SCHEMA_NAME NOT IN ('information_schema', 'performance_schema', 'mysql', 'sys') AND (p_catalogs IS NULL OR FIND_IN_SET(s.SCHEMA_NAME, REPLACE(p_catalogs, ', ', ',')) > 0);
  IF NOT EXISTS (SELECT 1 FROM tmp_model_file) THEN
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = '맞는 DB 가 없습니다.', MYSQL_ERRNO = 50003;
  END IF;

  IF p_execute THEN
    SELECT MIN(f.catalog_name) INTO v_db FROM tmp_model_file AS f;
    WHILE v_db IS NOT NULL DO
      CALL usp_get_schema_from_db(v_db, @neo_model_out);
      SET @neo_model_sql = CONCAT('SELECT CONVERT(@neo_model_out USING utf8mb4) INTO DUMPFILE ', QUOTE(CONCAT(v_path, '/', v_db, '.json')));
      PREPARE neo_model_stmt FROM @neo_model_sql;
      EXECUTE neo_model_stmt;
      DEALLOCATE PREPARE neo_model_stmt;
      UPDATE tmp_model_file SET executed = TRUE WHERE catalog_name = v_db;
      SELECT MIN(f.catalog_name) INTO v_db FROM tmp_model_file AS f WHERE NOT f.executed;
    END WHILE;
    SET @neo_model_out = NULL;
  END IF;

  SELECT f.catalog_name, CONCAT(v_path, '/', f.catalog_name, '.json') AS file_name,
         CONCAT('mysql --default-character-set=utf8mb4 -N -r -e "CALL usp_get_schema_from_db(', QUOTE(f.catalog_name), ', @j); SELECT @j" ', DATABASE(), ' > "', v_path, '/', f.catalog_name, '.json"') AS command, f.executed
  FROM   tmp_model_file AS f ORDER BY f.catalog_name;
END//

DELIMITER ;