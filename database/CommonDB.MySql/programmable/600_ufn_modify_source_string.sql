-- [Model] 정의 문자열 비교용 정리: 줄바꿈 · 탭 · 특수 공백을 공백 하나로, 앞뒤 공백 제거   (SQL Server: dbo.ufnModifySourceString)
DROP FUNCTION IF EXISTS ufn_modify_source_string;

DELIMITER //
CREATE FUNCTION ufn_modify_source_string(p_source LONGTEXT)
RETURNS LONGTEXT
DETERMINISTIC
NO SQL
BEGIN
  RETURN TRIM(REGEXP_REPLACE(REPLACE(REPLACE(COALESCE(p_source, ''), _utf8mb4 x'C2A0', ' '), _utf8mb4 x'E38080', ' '), '[[:space:]]+', ' '));
END//

DELIMITER ;