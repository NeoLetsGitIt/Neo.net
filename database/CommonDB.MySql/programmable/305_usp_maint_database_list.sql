-- [Maintenance] 대상 DB 목록 해석 → 임시 테이블 tmp_maint_database   (SQL Server: dbo.uspMaintDatabaseList)
--   NULL = 현재 DB, 'USER_DATABASES', 'SYSTEM_DATABASES'(mysql, sys), 'ALL_DATABASES', 'db1, sales%'(이름 · LIKE 패턴), '-db2'(제외)
--   information_schema 와 performance_schema 는 저장된 데이터가 없어 항상 뺀다.   p_show = TRUE 면 결과셋으로도 돌려준다.
DROP PROCEDURE IF EXISTS usp_maint_database_list;

DELIMITER //
CREATE PROCEDURE usp_maint_database_list(IN p_databases VARCHAR(2000), IN p_show BOOLEAN)
BEGIN
  DECLARE v_rest   VARCHAR(2000) DEFAULT CONCAT(REPLACE(COALESCE(p_databases, DATABASE()), ';', ','), ',');
  DECLARE v_token  VARCHAR(2000);
  DECLARE v_drop   BOOLEAN;

  DROP TEMPORARY TABLE IF EXISTS tmp_maint_database;
  CREATE TEMPORARY TABLE tmp_maint_database (database_name VARCHAR(64) NOT NULL PRIMARY KEY, is_system BOOLEAN NOT NULL, is_current BOOLEAN NOT NULL, included BOOLEAN NOT NULL DEFAULT FALSE, excluded BOOLEAN NOT NULL DEFAULT FALSE)
    ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;
  INSERT INTO tmp_maint_database (database_name, is_system, is_current)
  SELECT s.SCHEMA_NAME, s.SCHEMA_NAME IN ('mysql', 'sys'), s.SCHEMA_NAME = DATABASE() FROM information_schema.SCHEMATA AS s WHERE s.SCHEMA_NAME NOT IN ('information_schema', 'performance_schema');

  WHILE LOCATE(',', v_rest) > 0 DO
    SET v_token = TRIM(SUBSTRING_INDEX(v_rest, ',', 1)), v_rest = SUBSTRING(v_rest, LOCATE(',', v_rest) + 1);
    SET v_drop = LEFT(v_token, 1) = '-';
    IF v_drop THEN
      SET v_token = TRIM(SUBSTRING(v_token, 2));
    END IF;
    IF v_token <> '' THEN
      UPDATE tmp_maint_database
      SET    included = included OR NOT v_drop, excluded = excluded OR v_drop
      WHERE  CASE v_token WHEN 'ALL_DATABASES' THEN TRUE WHEN 'USER_DATABASES' THEN NOT is_system WHEN 'SYSTEM_DATABASES' THEN is_system ELSE database_name = v_token OR database_name LIKE v_token END;
    END IF;
  END WHILE;

  DELETE FROM tmp_maint_database WHERE excluded OR NOT included;

  IF p_show THEN
    SELECT d.database_name, d.is_system, d.is_current, (SELECT SUM(t.DATA_LENGTH + t.INDEX_LENGTH) FROM information_schema.TABLES AS t WHERE t.TABLE_SCHEMA = d.database_name) AS size_bytes
    FROM   tmp_maint_database AS d ORDER BY d.database_name;
  END IF;
END//

DELIMITER ;