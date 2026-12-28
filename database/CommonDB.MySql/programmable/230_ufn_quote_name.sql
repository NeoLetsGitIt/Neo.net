-- [Utility] 이름을 백틱으로 감싼다 (SQL Server 의 QUOTENAME). NULL 이면 NULL
DROP FUNCTION IF EXISTS ufn_quote_name;

DELIMITER //
CREATE FUNCTION ufn_quote_name(p_name VARCHAR(128))
RETURNS VARCHAR(300)
DETERMINISTIC
NO SQL
BEGIN
  RETURN CONCAT('`', REPLACE(p_name, '`', '``'), '`');
END//

DELIMITER ;