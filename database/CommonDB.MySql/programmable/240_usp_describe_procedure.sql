-- [Utility] 이 DB 의 프로시저 하나의 인자와 본문 (DBA 화면이 쓴다)
--   역할로만 EXECUTE 를 받은 계정에는 information_schema 가 프로시저를 보여 주지 않는다. 만든 계정의 권한으로 대신 읽는다.
--   결과셋 2개: 인자 (이름, 타입) / 본문. 없는 이름이면 둘 다 0행
DROP PROCEDURE IF EXISTS usp_describe_procedure;

DELIMITER //
CREATE PROCEDURE usp_describe_procedure(IN p_name VARCHAR(64))
BEGIN
  SELECT p.PARAMETER_NAME AS name, IF(p.DTD_IDENTIFIER = 'tinyint(1)', 'boolean', p.DTD_IDENTIFIER) AS type
  FROM   information_schema.PARAMETERS AS p WHERE p.SPECIFIC_SCHEMA = DATABASE() AND p.SPECIFIC_NAME = p_name AND p.ROUTINE_TYPE = 'PROCEDURE' ORDER BY p.ORDINAL_POSITION;
  SELECT r.ROUTINE_DEFINITION AS definition FROM information_schema.ROUTINES AS r WHERE r.ROUTINE_SCHEMA = DATABASE() AND r.ROUTINE_NAME = p_name AND r.ROUTINE_TYPE = 'PROCEDURE';
END//

DELIMITER ;
