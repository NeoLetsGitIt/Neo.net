DELIMITER //
-- [Config] 경로 하나의 값 변경   (SQL Server: dbo.uspConfigSetValue)
--   p_host_name NULL / '*' → 전역 값 변경.  p_reset_local(NULL = TRUE)이면 그 경로의 지역 값도 지운다.
--   p_host_name 지정       → 그 서버의 지역 값 (전역 노드를 복사해서 덮어씀, 미등록 호스트면 자동 등록).
--   값은 노드 타입에 맞아야 한다:  number = JSON 숫자,  bool = true/false,  list = JSON 배열,  string = 아무 문자열
--   null 노드는 값 모양으로 타입을 정한다.  json(객체) 노드는 바꿀 수 없다.
--   비밀(secret, 6) 노드: 값은 아무 문자열. p_secret TRUE = 비밀로 표시, FALSE = 해제(값 모양으로 타입), NULL = 지금 상태 유지.
--     전역에서 표시 · 해제하면 남아 있는 지역 값도 같이 바꾼다 (해제하면 string). 비밀 값은 로그 · 결과(old_value / new_value)에 남기지 않는다.
--   오류: CF002 잘못된 인자, CF003 경로 없음, CF004 타입 불일치, CF005 채널 모호 (MYSQL_ERRNO 5000x)
--   트랜잭션: usp_config_import_json 과 같음 (@@in_transaction + SAVEPOINT).
CREATE OR REPLACE PROCEDURE usp_config_set_value(
  IN p_server_type  INT,
  IN p_config_path  VARCHAR(500),
  IN p_value        LONGTEXT,
  IN p_host_name    VARCHAR(100),
  IN p_channel      VARCHAR(100),
  IN p_reset_local  BOOLEAN,
  IN p_secret       BOOLEAN   -- TRUE = 비밀로 표시, FALSE = 해제, NULL = 지금 상태 유지
)
BEGIN
  DECLARE v_is_global  BOOLEAN DEFAULT COALESCE(TRIM(p_host_name), '') IN ('', '*');
  DECLARE v_id         INT;
  DECLARE v_cnt        INT DEFAULT 0;
  DECLARE v_chan       VARCHAR(100);
  DECLARE v_type       TINYINT;
  DECLARE v_new_type   TINYINT;
  DECLARE v_old        LONGTEXT;
  DECLARE v_source     VARCHAR(6);
  DECLARE v_json_type  TINYINT;
  DECLARE v_val        LONGTEXT;
  DECLARE v_reset      INT DEFAULT 0;
  DECLARE v_msg        VARCHAR(4000);
  DECLARE v_own_tx     BOOLEAN DEFAULT @@in_transaction = 0;   -- 바깥 트랜잭션이 없으면 스스로 연다

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    IF v_own_tx THEN ROLLBACK; ELSE ROLLBACK TO SAVEPOINT sp_config; END IF;
    RESIGNAL;
  END;

  IF NOT v_own_tx THEN SAVEPOINT sp_config; END IF;

  IF p_server_type IS NULL OR p_config_path IS NULL OR LEFT(p_config_path, 1) <> '/' OR p_value IS NULL THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_server_type, p_config_path(/ 로 시작), p_value 가 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;

  SET v_id = IF(v_is_global, 0, ufn_config_server_id(p_host_name, p_server_type));

  -- 대상 노드 (지역 우선)
  SELECT COUNT(*) OVER (), e.channel, e.`type`, e.`value`, e.source
  INTO   v_cnt, v_chan, v_type, v_old, v_source
  FROM  (SELECT k.channel, k.`type`, k.`value`,
                IF(k.config_server_id = 0, 'global', 'local') AS source,
                ROW_NUMBER() OVER (PARTITION BY k.channel ORDER BY k.config_server_id DESC) AS rn
         FROM   config_key_value AS k
         WHERE  k.config_server_id IN (0, COALESCE(v_id, 0))
         AND    k.server_type = p_server_type
         AND    (p_channel IS NULL OR k.channel = p_channel)
         AND    k.full_key = p_config_path) AS e
  WHERE  e.rn = 1
  LIMIT  1;

  IF v_cnt = 0 THEN
    SET v_msg = LEFT(CONCAT('설정 경로가 없습니다: ', p_config_path), 128);
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50003;
  END IF;
  IF v_cnt > 1 THEN
    SET v_msg = LEFT(CONCAT('여러 채널에 같은 경로가 있습니다. p_channel 을 지정하세요: ', p_config_path), 128);
    SIGNAL SQLSTATE 'CF005' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50005;
  END IF;

  -- 값 검증 / 정규화
  IF JSON_VALID(p_value) THEN
    SET v_json_type = CASE JSON_TYPE(p_value) WHEN 'NULL' THEN 0 WHEN 'STRING' THEN 1 WHEN 'BOOLEAN' THEN 3
                                              WHEN 'ARRAY' THEN 4 WHEN 'OBJECT' THEN 5 ELSE 2 END;
  END IF;

  SET v_new_type = v_type;
  IF v_type = 5 THEN
    SET v_msg = LEFT(CONCAT('json(객체) 노드는 바꿀 수 없습니다 (usp_config_import_json 사용): ', p_config_path), 128);
    SIGNAL SQLSTATE 'CF004' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50004;
  ELSEIF p_secret OR (p_secret IS NULL AND v_type = 6) THEN
    SET v_new_type = 6;
  ELSEIF v_type IN (0, 6) THEN
    SET v_new_type = COALESCE(NULLIF(v_json_type, 5), 1);
  ELSEIF (v_type = 2 AND NOT (v_json_type <=> 2))
      OR (v_type = 3 AND LOWER(TRIM(p_value)) NOT IN ('true', 'false'))
      OR (v_type = 4 AND NOT (v_json_type <=> 4)) THEN
    SET v_msg = LEFT(CONCAT('값이 노드 타입(', CASE v_type WHEN 2 THEN 'number' WHEN 3 THEN 'bool' ELSE 'list' END,
                            ')에 맞지 않습니다: ', p_config_path, ' = ', p_value), 128);
    SIGNAL SQLSTATE 'CF004' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50004;
  END IF;

  SET v_val = CASE WHEN v_new_type = 0 THEN NULL
                   WHEN v_new_type = 3 THEN LOWER(TRIM(p_value))
                   WHEN v_new_type IN (2, 4) THEN TRIM(p_value)
                   ELSE p_value END;

  IF v_own_tx THEN START TRANSACTION; END IF;

  IF v_is_global THEN
    UPDATE config_key_value
    SET    `value` = v_val, `type` = v_new_type, updated = UTC_TIMESTAMP(3), updated_by = USER()
    WHERE  config_server_id = 0 AND server_type = p_server_type AND channel = v_chan AND full_key = p_config_path;

    IF COALESCE(p_reset_local, TRUE) THEN
      DELETE FROM config_key_value
      WHERE  config_server_id <> 0 AND server_type = p_server_type AND channel = v_chan AND full_key = p_config_path;
      SET v_reset = ROW_COUNT();
    ELSEIF (v_new_type = 6) <> (v_type = 6) THEN
      -- 남아 있는 지역 값도 비밀 표시를 따른다 (가려지지 않은 사본이 남지 않게)
      UPDATE config_key_value
      SET    `type` = IF(v_new_type = 6, 6, 1), updated = UTC_TIMESTAMP(3), updated_by = USER()
      WHERE  config_server_id <> 0 AND server_type = p_server_type AND channel = v_chan AND full_key = p_config_path
      AND    `type` IN (1, 2, 3, 4, 6);
    END IF;
  ELSE
    IF v_id IS NULL THEN
      CALL usp_config_register_server(p_host_name, p_server_type, NULL, v_id);
    END IF;

    IF EXISTS (SELECT 1 FROM config_key_value
               WHERE config_server_id = v_id AND server_type = p_server_type AND channel = v_chan AND full_key = p_config_path) THEN
      UPDATE config_key_value
      SET    `value` = v_val, `type` = v_new_type, updated = UTC_TIMESTAMP(3), updated_by = USER()
      WHERE  config_server_id = v_id AND server_type = p_server_type AND channel = v_chan AND full_key = p_config_path;
    ELSE
      INSERT INTO config_key_value (config_server_id, server_type, channel, full_key, parent_key, depth, `key`, `type`, `value`, ordinal, updated_by)
      SELECT v_id, g.server_type, g.channel, g.full_key, g.parent_key, g.depth, g.`key`, v_new_type, v_val, g.ordinal, USER()
      FROM   config_key_value AS g
      WHERE  g.config_server_id = 0 AND g.server_type = p_server_type AND g.channel = v_chan AND g.full_key = p_config_path;
    END IF;
  END IF;

  INSERT INTO log_config_request (config_server_id, server_type, channel, config_path, procedure_name, login_name, client_host, `value`)
  VALUES (v_id, p_server_type, v_chan, p_config_path, 'usp_config_set_value', USER(), SUBSTRING_INDEX(USER(), '@', -1),
          IF(6 IN (v_type, v_new_type), NULL, p_value));   -- 비밀 값은 로그에 남기지 않는다

  IF v_own_tx THEN COMMIT; ELSE RELEASE SAVEPOINT sp_config; END IF;

  SELECT v_id AS config_server_id, p_server_type AS server_type, v_chan AS channel, p_config_path AS full_key,
         v_source AS old_source, IF(v_type = 6, NULL, v_old) AS old_value, IF(v_new_type = 6, NULL, v_val) AS new_value,
         CASE v_new_type WHEN 0 THEN 'null' WHEN 1 THEN 'string' WHEN 2 THEN 'number'
                         WHEN 3 THEN 'bool' WHEN 4 THEN 'list' WHEN 6 THEN 'secret' END AS type_desc,
         v_reset AS local_reset;
END //
DELIMITER ;
