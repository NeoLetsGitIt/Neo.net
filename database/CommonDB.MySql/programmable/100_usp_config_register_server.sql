-- [Config] 서버 등록 (있으면 server_no 만 갱신)   (SQL Server: dbo.uspConfigRegisterServer)
--   INSERT ... ON DUPLICATE KEY UPDATE 한 문장 + LAST_INSERT_ID(expr) 로 기존 id 도 돌려받는다.
--   트랜잭션을 열지 않는다 (다른 프로시저 안에서 불린다).
--   오류: SQLSTATE CF002 (MYSQL_ERRNO 50002) 잘못된 인자
DROP PROCEDURE IF EXISTS usp_config_register_server;

DELIMITER //
CREATE PROCEDURE usp_config_register_server(
  IN  p_host_name         VARCHAR(100),
  IN  p_server_type       INT,
  IN  p_server_no         INT,
  OUT p_config_server_id  INT
)
BEGIN
  SET p_host_name = TRIM(p_host_name);

  IF COALESCE(p_host_name, '') IN ('', '*') OR p_server_type IS NULL OR p_server_type NOT BETWEEN 0 AND 255 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_host_name(* 제외)과 p_server_type(0~255) 이 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;

  INSERT INTO config_server (server_type, host_name, server_no)
  VALUES (p_server_type, p_host_name, p_server_no) AS new
  ON DUPLICATE KEY UPDATE
    config_server_id = LAST_INSERT_ID(config_server.config_server_id),
    row_version      = config_server.row_version + (NOT (COALESCE(new.server_no, config_server.server_no) <=> config_server.server_no)),   -- 바뀔 때만 (server_no 보다 먼저 계산)
    server_no        = COALESCE(new.server_no, config_server.server_no);

  SET p_config_server_id = LAST_INSERT_ID();
END //
DELIMITER ;
