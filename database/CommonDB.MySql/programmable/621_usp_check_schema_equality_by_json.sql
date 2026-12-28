-- [Model] 두 명세 문서 비교: 종류마다 다른 개체 수 (모두 0 이면 같다)   (SQL Server: dbo.uspCheckSchemaEqualityByXML)
--   무엇이 다른지는 usp_compare_schema_object(p_source, p_target, 종류) 로 본다.   오류: CF002 문서가 없음
DROP PROCEDURE IF EXISTS usp_check_schema_equality_by_json;

DELIMITER //
CREATE PROCEDURE usp_check_schema_equality_by_json(IN p_source LONGTEXT, IN p_target LONGTEXT)
BEGIN
  CALL usp_schema_diff(p_source, p_target, NULL);
  SELECT JSON_UNQUOTE(JSON_EXTRACT(p_source, '$.catalog')) AS catalog_name, n.no AS object_type, ufn_schema_object_type(n.no) AS type_name, COUNT(DISTINCT d.object_name) AS mismatch_count
  FROM   JSON_TABLE('[1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16,17,18]', '$[*]' COLUMNS (no INT PATH '$')) AS n
  LEFT   JOIN tmp_model_difference AS d ON d.object_type = n.no
  GROUP  BY n.no ORDER BY n.no;
END//

DELIMITER ;