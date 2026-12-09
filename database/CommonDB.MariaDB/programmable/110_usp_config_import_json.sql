DELIMITER //
-- [Config] JSON 설정 문서 등록 (같은 서버/종류/채널의 기존 노드는 통째로 교체)   (SQL Server: dbo.uspConfigImportJson)
--   p_host_name NULL / '*' → 전역(0) 문서.  그 외 → 그 서버의 지역 문서 (미등록 호스트면 자동 등록).
--   프로시저는 기본값 인자가 없다: 모든 인자를 넘기고 NULL = 기본값 (p_channel '', p_keep_orphan_local FALSE).
--   거부 (CF002): JSON 객체가 아님 / 빈 키 / '/' 포함 키 / 키 200자·경로 500자 초과 / 깊이 30 초과
--     / 같은 객체 안의 중복 키
--   지역 문서가 전역과 같은 경로에서 객체↔값 타입이 다르면 거부 (CF004).
--   지금 비밀(secret)인 경로(이 서버 또는 전역)의 값은 다시 등록해도 비밀로 남는다. 비밀이 든 문서는 로그에 원문을 남기지 않는다.
--   전역 문서를 바꾸면 새 전역에 없는 경로의 지역 값은 지운다 (p_keep_orphan_local = TRUE 면 유지).
--   트랜잭션: @@in_transaction 으로 바깥 트랜잭션을 확인한다 (SQL Server 의 @@TRANCOUNT 패턴).
--     없으면 스스로 START TRANSACTION / COMMIT, 있으면 SAVEPOINT 까지만 되돌리고 바깥 트랜잭션은 그대로 둔다.
CREATE OR REPLACE PROCEDURE usp_config_import_json(
  IN p_server_type        INT,
  IN p_json               LONGTEXT,
  IN p_channel            VARCHAR(100),
  IN p_host_name          VARCHAR(100),
  IN p_server_no          INT,
  IN p_keep_orphan_local  BOOLEAN
)
BEGIN
  DECLARE v_is_global  BOOLEAN DEFAULT COALESCE(TRIM(p_host_name), '') IN ('', '*');
  DECLARE v_id         INT;
  DECLARE v_bad        VARCHAR(4000);
  DECLARE v_msg        VARCHAR(4000);
  DECLARE v_deleted    INT DEFAULT 0;
  DECLARE v_inserted   INT DEFAULT 0;
  DECLARE v_orphans    INT DEFAULT 0;
  DECLARE v_own_tx     BOOLEAN DEFAULT @@in_transaction = 0;   -- 바깥 트랜잭션이 없으면 스스로 연다

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    IF v_own_tx THEN ROLLBACK; ELSE ROLLBACK TO SAVEPOINT sp_config; END IF;
    RESIGNAL;
  END;

  IF NOT v_own_tx THEN SAVEPOINT sp_config; END IF;

  SET p_channel = COALESCE(p_channel, '');

  IF p_server_type IS NULL OR p_server_type NOT BETWEEN 0 AND 255 OR p_json IS NULL OR COALESCE(JSON_VALID(p_json), 0) = 0 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_server_type(0~255) 과 JSON 객체 형식의 p_json 이 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;
  IF JSON_TYPE(p_json) <> 'OBJECT' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_json 은 JSON 객체({ ... }) 여야 합니다.', MYSQL_ERRNO = 50002;
  END IF;

  -- 1) 펼치기 → tmp_config_node
  CALL usp_config_flatten_json(p_json, FALSE);

  -- 2) 검증
  SET v_bad = NULL;
  SELECT n.full_key INTO v_bad
  FROM   tmp_config_node AS n
  WHERE  n.depth > 0
  AND    (n.key_name = '' OR LOCATE('/', n.key_name) > 0 OR CHAR_LENGTH(n.key_name) > 200 OR CHAR_LENGTH(n.full_key) > 500)
  ORDER  BY n.depth, n.full_key
  LIMIT  1;
  IF v_bad IS NOT NULL THEN
    SET v_msg = LEFT(CONCAT('사용할 수 없는 키 (빈 키, / 포함, 키 200자 / 경로 500자 초과): ', v_bad), 128);
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50002;
  END IF;

  IF EXISTS (SELECT 1 FROM tmp_config_node AS n WHERE n.too_deep) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'JSON 깊이가 30 을 넘습니다.', MYSQL_ERRNO = 50002;
  END IF;

  SELECT n.full_key INTO v_bad
  FROM   tmp_config_node AS n
  WHERE  n.dup_keys
  ORDER  BY n.depth, n.full_key
  LIMIT  1;
  IF v_bad IS NOT NULL THEN
    SET v_msg = LEFT(CONCAT('중복된 키가 있는 객체: ', v_bad), 128);
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50002;
  END IF;

  -- 3) 대상 서버
  IF v_is_global THEN
    SET v_id = 0;
  ELSE
    SET v_id = ufn_config_server_id(p_host_name, p_server_type);

    SELECT n.full_key INTO v_bad
    FROM   tmp_config_node AS n
    JOIN   config_key_value AS g
           ON  g.config_server_id = 0 AND g.server_type = p_server_type AND g.channel = p_channel
           AND g.full_key = n.full_key
    WHERE  (n.`type` = 5) <> (g.`type` = 5)
    ORDER  BY n.depth, n.full_key
    LIMIT  1;
    IF v_bad IS NOT NULL THEN
      SET v_msg = LEFT(CONCAT('전역 설정과 객체/값 타입이 다른 경로: ', v_bad), 128);
      SIGNAL SQLSTATE 'CF004' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50004;
    END IF;
  END IF;

  -- 비밀 표시 유지: 지금 이 서버(또는 전역)에서 비밀인 경로의 값 노드는 다시 등록해도 비밀 (JSON 에는 표시할 방법이 없다)
  UPDATE tmp_config_node AS n
  SET    n.`type` = 6
  WHERE  n.`type` IN (1, 2, 3, 4)
  AND    EXISTS (SELECT 1 FROM config_key_value AS k
                 WHERE k.config_server_id IN (0, COALESCE(v_id, 0)) AND k.server_type = p_server_type AND k.channel = p_channel
                 AND k.full_key = n.full_key AND k.`type` = 6);

  -- 4) 교체
  IF v_own_tx THEN START TRANSACTION; END IF;

  IF v_id IS NULL THEN
    CALL usp_config_register_server(p_host_name, p_server_type, p_server_no, v_id);
  END IF;

  DELETE FROM config_key_value
  WHERE  config_server_id = v_id AND server_type = p_server_type AND channel = p_channel;
  SET v_deleted = ROW_COUNT();

  INSERT INTO config_key_value (config_server_id, server_type, channel, full_key, parent_key, depth, `key`, `type`, `value`, ordinal, updated_by)
  SELECT v_id, p_server_type, p_channel, n.full_key, n.parent_key, n.depth, n.key_name, n.`type`, n.`value`, n.ordinal, USER()
  FROM   tmp_config_node AS n;
  SET v_inserted = ROW_COUNT();

  IF v_is_global AND NOT COALESCE(p_keep_orphan_local, FALSE) THEN
    DELETE l
    FROM   config_key_value AS l
    WHERE  l.config_server_id <> 0
    AND    l.server_type = p_server_type
    AND    l.channel = p_channel
    AND    NOT EXISTS (SELECT 1 FROM tmp_config_node AS n
                       WHERE n.full_key = l.full_key AND (n.`type` = 5) = (l.`type` = 5));
    SET v_orphans = ROW_COUNT();
  END IF;

  INSERT INTO log_config_request (config_server_id, server_type, channel, config_path, procedure_name, login_name, client_host, `value`)
  VALUES (v_id, p_server_type, p_channel, '/', 'usp_config_import_json', USER(), SUBSTRING_INDEX(USER(), '@', -1),
          IF(EXISTS (SELECT 1 FROM tmp_config_node WHERE `type` = 6), NULL, p_json));   -- 비밀이 든 문서는 로그에 남기지 않는다

  IF v_own_tx THEN COMMIT; ELSE RELEASE SAVEPOINT sp_config; END IF;

  SELECT v_id AS config_server_id, p_server_type AS server_type, p_channel AS channel,
         v_deleted AS deleted_nodes, v_inserted AS inserted_nodes, v_orphans AS orphan_local_deleted;
END //
DELIMITER ;
