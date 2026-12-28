-- [Model] 서버에 있는 명세 파일(UTF-8 JSON)을 읽는다   (SQL Server: dbo.uspGetXmlFromFile)
--   읽지 못하거나 JSON 이 아니면 p_json = NULL. FILE 권한과 secure_file_priv 안의 경로가 필요하고, 파일은 max_allowed_packet 보다 작아야 한다.
DROP PROCEDURE IF EXISTS usp_get_json_from_file;

DELIMITER //
CREATE PROCEDURE usp_get_json_from_file(IN p_file_name VARCHAR(500), IN p_file_path VARCHAR(1000), OUT p_json LONGTEXT)
BEGIN
  DECLARE v_blob  LONGBLOB DEFAULT LOAD_FILE(CONCAT(TRIM(TRAILING '\\' FROM TRIM(TRAILING '/' FROM p_file_path)), '/', p_file_name));

  IF LEFT(v_blob, 3) = x'EFBBBF' THEN
    SET v_blob = SUBSTRING(v_blob, 4);
  END IF;
  SET p_json = CONVERT(v_blob USING utf8mb4);
  IF p_json IS NOT NULL AND NOT JSON_VALID(p_json) THEN
    SET p_json = NULL;
  END IF;
END//

DELIMITER ;