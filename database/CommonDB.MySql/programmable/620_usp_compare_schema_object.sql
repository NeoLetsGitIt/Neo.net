-- [Model] 두 명세 문서에서 한 종류의 개체를 비교   (SQL Server: dbo.uspCompareSchemaObject)
--   difference: SOURCE_ONLY(대상에 없음) / TARGET_ONLY(원본에 없음) / DIFFERENT(다른 속성마다 한 행).  column_id 는 비교하지 않는다.
--   정의 문자열은 공백 · 줄바꿈 차이를 무시한다 (ufn_modify_source_string).   p_object_type NULL = 모든 종류
--   MySQL 과 MariaDB 의 문서끼리는 표기가 달라 비교할 수 없다.   오류: CF002 문서가 없음, CF005 없는 종류 번호
DROP PROCEDURE IF EXISTS usp_compare_schema_object;

DELIMITER //
CREATE PROCEDURE usp_compare_schema_object(IN p_source LONGTEXT, IN p_target LONGTEXT, IN p_object_type INT)
BEGIN
  CALL usp_schema_diff(p_source, p_target, p_object_type);
  SELECT JSON_UNQUOTE(JSON_EXTRACT(p_source, '$.catalog')) AS catalog_name, ufn_schema_object_type(d.object_type) AS object_type, d.object_name, d.difference, d.field, d.source_value, d.target_value
  FROM   tmp_model_difference AS d ORDER BY d.object_type, d.object_name, d.field;
END//

DELIMITER ;