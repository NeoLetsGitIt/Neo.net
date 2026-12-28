-- [Transfer] 서버에 있는 이전 데이터 파일(JSON 문서)을 읽어 transfer_data 에 저장   (SQL Server: dbo.uspTransferImportFile)
--   저장한 뒤 usp_transfer_import 로 가져온다. UTF-8 만 읽는다 (앞의 BOM 은 무시). FILE 권한과 secure_file_priv 안의 경로가 필요하고, 파일은 max_allowed_packet 보다 작아야 한다.
--   오류: CF002 잘못된 인자 / 읽을 수 없는 파일 / JSON 아님, CF004 이미 저장된 transfer_no
DROP PROCEDURE IF EXISTS usp_transfer_import_file;

DELIMITER //
CREATE PROCEDURE usp_transfer_import_file(
  IN p_transfer_no  BIGINT,
  IN p_file_path    VARCHAR(1000),
  IN p_rule_set     VARCHAR(100),     -- 기록용
  IN p_overwrite    BOOLEAN
)
BEGIN
  DECLARE v_blob  LONGBLOB;

  IF p_transfer_no IS NULL OR TRIM(COALESCE(p_file_path, '')) = '' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_transfer_no 와 p_file_path 가 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;
  SET v_blob = LOAD_FILE(TRIM(p_file_path));
  IF v_blob IS NULL THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '파일을 읽지 못했습니다 (경로, FILE 권한, secure_file_priv, max_allowed_packet 확인).', MYSQL_ERRNO = 50002;
  END IF;
  IF LEFT(v_blob, 3) = x'EFBBBF' THEN
    SET v_blob = SUBSTRING(v_blob, 4);
  END IF;
  CALL usp_transfer_save_data(p_transfer_no, CONVERT(v_blob USING utf8mb4), p_rule_set, p_overwrite);
END//

DELIMITER ;
