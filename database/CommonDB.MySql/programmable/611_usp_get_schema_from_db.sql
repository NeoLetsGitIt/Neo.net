-- [Model] DB 하나의 전체 명세 문서(JSON)   (SQL Server: dbo.uspGetSchemaFromDB — XML 대신 JSON)
--   { "catalog": DB 이름, "engine": ..., "TABLE_LIST": [...], "TABLE_COLUMN_LIST": [...], ... }   p_catalog_name NULL = 이 DB
--   예: CALL usp_get_schema_from_db(NULL, @json); SELECT @json;   오류: CF003 없는 DB
DROP PROCEDURE IF EXISTS usp_get_schema_from_db;

DELIMITER //
CREATE PROCEDURE usp_get_schema_from_db(IN p_catalog_name VARCHAR(64), OUT p_json LONGTEXT)
BEGIN
  DECLARE v_type  INT DEFAULT 0;
  DECLARE v_part  LONGTEXT;
  DECLARE v_doc   LONGTEXT DEFAULT CONCAT('{"catalog":', JSON_QUOTE(COALESCE(p_catalog_name, DATABASE())), ',"engine":"MySQL"');

  WHILE v_type < 18 DO
    SET v_type = v_type + 1;
    CALL usp_get_schema_object_by_type(p_catalog_name, v_type, v_part);
    SET v_doc = CONCAT(v_doc, ',\n"', ufn_schema_object_type(v_type), '_LIST":', v_part);
  END WHILE;
  SET p_json = CONCAT(v_doc, '}');
END//

DELIMITER ;