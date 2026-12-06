DELIMITER //
-- [Config] 서버별 지역 값 삭제 (→ 전역 값으로 되돌림)   (SQL Server: dbo.uspConfigDeleteLocal)
--   p_server_type NULL = 호스트가 한 종류로만 등록되어 있을 때 그 종류.
--   p_config_path NULL / '/' = 그 서버의 지역 값 전부, 아니면 그 경로와 하위 경로.  p_channel NULL = 모든 채널.
--   오류: CF002 잘못된 인자, CF003 등록되지 않은 호스트
CREATE OR REPLACE PROCEDURE usp_config_delete_local(
  IN p_host_name    VARCHAR(100),
  IN p_server_type  INT,
  IN p_config_path  VARCHAR(500),
  IN p_channel      VARCHAR(100)
)
BEGIN
  DECLARE v_cnt      INT DEFAULT 0;
  DECLARE v_id       INT;
  DECLARE v_type     INT;
  DECLARE v_deleted  INT DEFAULT 0;
  DECLARE v_msg      VARCHAR(4000);
  DECLARE v_own_tx     BOOLEAN DEFAULT @@in_transaction = 0;   -- 바깥 트랜잭션이 없으면 스스로 연다

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    IF v_own_tx THEN ROLLBACK; ELSE ROLLBACK TO SAVEPOINT sp_config; END IF;
    RESIGNAL;
  END;

  IF NOT v_own_tx THEN SAVEPOINT sp_config; END IF;

  IF COALESCE(TRIM(p_host_name), '') IN ('', '*') OR (p_config_path IS NOT NULL AND LEFT(p_config_path, 1) <> '/') THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_host_name(* 제외)이 필요하고 p_config_path 는 / 로 시작해야 합니다.', MYSQL_ERRNO = 50002;
  END IF;

  SELECT COUNT(*), MAX(s.config_server_id), COALESCE(p_server_type, MAX(s.server_type))
  INTO   v_cnt, v_id, v_type
  FROM   config_server AS s
  WHERE  s.host_name = p_host_name
  AND    (p_server_type IS NULL OR s.server_type = p_server_type);

  IF v_cnt = 0 THEN
    SET v_msg = LEFT(CONCAT('등록되지 않은 호스트입니다: ', p_host_name), 128);
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50003;
  END IF;
  IF v_cnt > 1 THEN
    SET v_msg = LEFT(CONCAT('호스트가 여러 서버 종류로 등록되어 있습니다. p_server_type 을 지정하세요: ', p_host_name), 128);
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50002;
  END IF;

  SET p_config_path = NULLIF(p_config_path, '/');

  IF v_own_tx THEN START TRANSACTION; END IF;

  DELETE FROM config_key_value
  WHERE  config_server_id = v_id
  AND    server_type = v_type
  AND    (p_channel IS NULL OR channel = p_channel)
  AND    (p_config_path IS NULL
          OR full_key = p_config_path
          OR LEFT(full_key, CHAR_LENGTH(p_config_path) + 1) = CONCAT(p_config_path, '/'));
  SET v_deleted = ROW_COUNT();

  INSERT INTO log_config_request (config_server_id, server_type, channel, config_path, procedure_name, login_name, client_host, `value`)
  VALUES (v_id, v_type, p_channel, COALESCE(p_config_path, '/'), 'usp_config_delete_local', USER(), SUBSTRING_INDEX(USER(), '@', -1),
          CONCAT('deleted ', v_deleted));

  IF v_own_tx THEN COMMIT; ELSE RELEASE SAVEPOINT sp_config; END IF;

  SELECT v_id AS config_server_id, v_type AS server_type, v_deleted AS deleted_nodes;
END //
DELIMITER ;
