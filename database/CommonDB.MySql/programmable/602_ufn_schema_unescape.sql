-- [Model] information_schema 가 \' 와 \\ 로 바꿔 돌려주는 식(기본값 · 생성 컬럼 · CHECK · 함수 인덱스)을 원래대로
DROP FUNCTION IF EXISTS ufn_schema_unescape;

DELIMITER //
CREATE FUNCTION ufn_schema_unescape(p_expression LONGTEXT)
RETURNS LONGTEXT
DETERMINISTIC
NO SQL
BEGIN
  RETURN REPLACE(REPLACE(REPLACE(REPLACE(p_expression, '\\\\', CHAR(1 USING utf8mb4)), '\\''', ''''), '\\n', '\n'), CHAR(1 USING utf8mb4), '\\');
END//

DELIMITER ;