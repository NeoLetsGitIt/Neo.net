-- [Config] 경로 아래 설정 목록 조회 (지역 우선, 없으면 전역)   (SQL Server: dbo.uspConfigGetList)
--   NULL = 기본값: p_config_path '/', p_recursive TRUE, p_include_objects FALSE, p_channel 모든 채널.
--   비밀(secret) 값은 p_reveal_secrets = TRUE 가 아니면 value 가 NULL (type_desc 는 'secret').
--   p_recursive = TRUE 면 모든 하위 경로, FALSE 면 바로 아래 자식만. 경로가 값 노드면 그 한 행.
--   등록되지 않은 호스트는 전역 설정을 받는다. 경로가 없으면 0행.
--   오류: CF002 잘못된 인자
DROP PROCEDURE IF EXISTS usp_config_get_list;

DELIMITER //
CREATE PROCEDURE usp_config_get_list(
  IN p_server_type      INT,
  IN p_config_path      VARCHAR(500),
  IN p_host_name        VARCHAR(100),
  IN p_channel          VARCHAR(100),
  IN p_recursive        BOOLEAN,
  IN p_include_objects  BOOLEAN,
  IN p_reveal_secrets   BOOLEAN   -- TRUE = 비밀 값도 그대로 (서버 내부 · 워커 전용, API 는 넘기지 않는다)
)
BEGIN
  DECLARE v_id      INT;
  DECLARE v_prefix  VARCHAR(501);

  SET p_config_path     = COALESCE(p_config_path, '/');
  SET p_recursive       = COALESCE(p_recursive, TRUE);
  SET p_include_objects = COALESCE(p_include_objects, FALSE);

  IF p_server_type IS NULL OR LEFT(p_config_path, 1) <> '/' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_server_type 과 p_config_path(/ 로 시작) 가 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;

  SET v_id = COALESCE(ufn_config_server_id(p_host_name, p_server_type), 0);
  SET v_prefix = IF(p_config_path = '/', '/', CONCAT(p_config_path, '/'));

  INSERT INTO log_config_request (config_server_id, server_type, channel, config_path, procedure_name, login_name, client_host)
  VALUES (v_id, p_server_type, p_channel, p_config_path, 'usp_config_get_list', USER(), SUBSTRING_INDEX(USER(), '@', -1));

  SELECT e.channel, e.full_key, e.`key`, e.type_desc,
         IF(e.`type` = 6 AND NOT COALESCE(p_reveal_secrets, FALSE), NULL, e.`value`) AS `value`,   -- 비밀 값은 가린다
         e.source, e.updated, e.updated_by
  FROM  (SELECT k.*, IF(k.config_server_id = 0, 'global', 'local') AS source,
                ROW_NUMBER() OVER (PARTITION BY k.channel, k.full_key ORDER BY k.config_server_id DESC) AS rn
         FROM   config_key_value AS k
         WHERE  k.config_server_id IN (0, v_id)
         AND    k.server_type = p_server_type
         AND    (p_channel IS NULL OR k.channel = p_channel)) AS e
  WHERE  e.rn = 1
  AND    (p_include_objects OR e.`type` <> 5)
  AND    (    e.full_key = p_config_path
          OR (p_recursive     AND LEFT(e.full_key, CHAR_LENGTH(v_prefix)) = v_prefix AND e.full_key <> p_config_path)
          OR (NOT p_recursive AND e.parent_key = p_config_path))
  ORDER  BY e.channel, e.full_key;
END //
DELIMITER ;
