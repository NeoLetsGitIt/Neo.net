-- [System] 오류 정보를 한 행으로 출력   (SQL Server: dbo.uspLogErrorPrint)
--   다른 프로시저의 오류 정보는 읽을 수 없어 값을 인자로 받는다. PRINT 가 없어서 결과셋으로 돌려준다.
DROP PROCEDURE IF EXISTS usp_log_error_print;

DELIMITER //
CREATE PROCEDURE usp_log_error_print(
  IN p_error_number  INT,
  IN p_sql_state     VARCHAR(5),
  IN p_message       TEXT,
  IN p_procedure     VARCHAR(128)
)
BEGIN
  SELECT CONCAT('Error ', COALESCE(p_error_number, 0), ', State ', COALESCE(p_sql_state, '-'), ', Procedure ', COALESCE(p_procedure, '-')) AS error_info, p_message AS error_message;
END//

DELIMITER ;