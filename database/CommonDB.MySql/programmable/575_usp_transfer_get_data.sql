-- [Transfer] 저장된 이전 데이터를 문서(JSON) 하나로 돌려준다: { "data_key": [ 행, ... ], ... }   (SQL Server: dbo.uspTransferGetData)
--   다른 서버로 옮길 때 원본에서 이 문서를 받아 대상에서 usp_transfer_save_data 로 저장한다. SQL 안에서는 ufn_transfer_document(p_transfer_no) 를 쓴다.
--   오류: CF002 잘못된 인자, CF003 데이터 없음
DROP PROCEDURE IF EXISTS usp_transfer_get_data;

DELIMITER //
CREATE PROCEDURE usp_transfer_get_data(IN p_transfer_no BIGINT)
BEGIN
  IF p_transfer_no IS NULL THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_transfer_no 가 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no) THEN
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = '저장된 이전 데이터가 없습니다.', MYSQL_ERRNO = 50003;
  END IF;
  SELECT ufn_transfer_document(p_transfer_no) AS json_data;
END//

DELIMITER ;