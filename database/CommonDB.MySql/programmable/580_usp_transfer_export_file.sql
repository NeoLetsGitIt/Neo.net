-- [Transfer] 저장된 이전 데이터를 파일로 쓴다 (UTF-8)   (SQL Server: dbo.uspTransferExportFile)
--   먼저 usp_transfer_export 로 데이터를 저장해 두어야 한다. 파일은 usp_transfer_import_file 로 읽는다.
--   p_execute = FALSE(기본) 면 실행할 명령만 돌려준다 (파일이 명령을 실행한 PC 에 생긴다).
--   p_execute = TRUE 면 서버의 p_file_path 에 쓴다: FILE 권한과 secure_file_priv 안의 경로가 필요하고, 이미 있는 파일은 덮어쓰지 못한다.
--   오류: CF002 잘못된 인자, CF003 데이터 없음
DROP PROCEDURE IF EXISTS usp_transfer_export_file;

DELIMITER //
CREATE PROCEDURE usp_transfer_export_file(IN p_transfer_no BIGINT, IN p_file_path VARCHAR(1000), IN p_execute BOOLEAN)
BEGIN
  DECLARE v_path  VARCHAR(1000) DEFAULT TRIM(p_file_path);
  DECLARE v_rows  BIGINT;

  IF p_transfer_no IS NULL OR COALESCE(v_path, '') = '' OR LOCATE('"', v_path) > 0 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_transfer_no 와 p_file_path(따옴표 없이) 가 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no) THEN
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = '저장된 이전 데이터가 없습니다.', MYSQL_ERRNO = 50003;
  END IF;

  IF p_execute THEN
    CALL usp_transfer_run_query(CONCAT('SELECT CONVERT(ufn_transfer_document(', p_transfer_no, ') USING utf8mb4) INTO DUMPFILE ', QUOTE(v_path)), v_rows);
  END IF;
  SELECT p_transfer_no AS transfer_no, v_path AS file_path,
         CONCAT('mysql --default-character-set=utf8mb4 -N -r -e "CALL usp_transfer_get_data(', p_transfer_no, ')" ', DATABASE(), ' > "', v_path, '"') AS command, COALESCE(p_execute, FALSE) AS executed;
END//

DELIMITER ;