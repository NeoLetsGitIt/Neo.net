-- [Model] 명세 문서와 DB 비교   (SQL Server: dbo.uspCheckSchemaEqualityBetweenXMLandCatalog)   p_catalog_name NULL = 이 DB
DROP PROCEDURE IF EXISTS usp_check_schema_equality_between_json_and_catalog;

DELIMITER //
CREATE PROCEDURE usp_check_schema_equality_between_json_and_catalog(IN p_source LONGTEXT, IN p_catalog_name VARCHAR(64))
BEGIN
  DECLARE v_target  LONGTEXT;

  CALL usp_get_schema_from_db(p_catalog_name, v_target);
  CALL usp_check_schema_equality_by_json(p_source, v_target);
END//

DELIMITER ;