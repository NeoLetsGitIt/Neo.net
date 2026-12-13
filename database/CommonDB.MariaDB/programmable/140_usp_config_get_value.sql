DELIMITER //
-- [Config] 경로 하나의 값 조회 (지역 우선, 없으면 전역)   (SQL Server: dbo.uspConfigGetValue)
--   값 노드면 그 값, json(객체) 노드면 그 아래 전체를 JSON 문자열로 조립 ('/' = 문서 전체).
--   등록되지 않은 호스트는 전역 설정을 받는다.  경로가 없으면 오류 없이 0행.
--   결과: channel, value_type, value, source
--   비밀(secret) 값은 p_reveal_secrets = TRUE 가 아니면 NULL (객체 JSON 안에서는 null) — value_type 은 'secret'.
--   오류: CF002 잘못된 인자, CF005 채널 모호
--   객체 조립: 가장 깊은 곳부터 한 단계씩 GROUP_CONCAT. MariaDB 임시 테이블도 한 문장에서 두 번 참조할 수 없어
--   (Can't reopen table) 자식 집계를 tmp_config_json_agg 에 따로 담는다.
CREATE OR REPLACE PROCEDURE usp_config_get_value(
  IN p_server_type  INT,
  IN p_config_path  VARCHAR(500),
  IN p_host_name    VARCHAR(100),
  IN p_channel      VARCHAR(100),
  IN p_reveal_secrets  BOOLEAN   -- TRUE = 비밀 값도 그대로 (서버 내부 · 워커 전용, API 는 넘기지 않는다). NULL = FALSE
)
proc: BEGIN
  DECLARE v_id         INT;
  DECLARE v_cnt        INT DEFAULT 0;
  DECLARE v_chan       VARCHAR(100);
  DECLARE v_type       TINYINT;
  DECLARE v_value      LONGTEXT;
  DECLARE v_type_desc  VARCHAR(6);
  DECLARE v_source     VARCHAR(6);
  DECLARE v_prefix     VARCHAR(501);
  DECLARE v_depth      INT;
  DECLARE v_min_depth  INT;
  DECLARE v_msg        VARCHAR(4000);
  DECLARE v_gc_len     BIGINT UNSIGNED DEFAULT @@SESSION.group_concat_max_len;

  IF p_server_type IS NULL OR p_config_path IS NULL OR LEFT(p_config_path, 1) <> '/' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_server_type 과 p_config_path(/ 로 시작) 가 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;

  SET v_id = COALESCE(ufn_config_server_id(p_host_name, p_server_type), 0);   -- 미등록 호스트 → 전역

  SELECT COUNT(*) OVER (), e.channel, e.`type`, e.`value`, e.type_desc, e.source
  INTO   v_cnt, v_chan, v_type, v_value, v_type_desc, v_source
  FROM  (SELECT k.channel, k.`type`, k.`value`, k.type_desc,
                IF(k.config_server_id = 0, 'global', 'local') AS source,
                ROW_NUMBER() OVER (PARTITION BY k.channel ORDER BY k.config_server_id DESC) AS rn
         FROM   config_key_value AS k
         WHERE  k.config_server_id IN (0, v_id)
         AND    k.server_type = p_server_type
         AND    (p_channel IS NULL OR k.channel = p_channel)
         AND    k.full_key = p_config_path) AS e
  WHERE  e.rn = 1
  LIMIT  1;

  IF v_cnt > 1 THEN
    SET v_msg = LEFT(CONCAT('여러 채널에 같은 경로가 있습니다. p_channel 을 지정하세요: ', p_config_path), 128);
    SIGNAL SQLSTATE 'CF005' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50005;
  END IF;

  INSERT INTO log_config_request (config_server_id, server_type, channel, config_path, procedure_name, login_name, client_host)
  VALUES (v_id, p_server_type, COALESCE(v_chan, p_channel), p_config_path, 'usp_config_get_value', USER(), SUBSTRING_INDEX(USER(), '@', -1));

  IF v_cnt = 0 THEN
    SELECT NULL AS channel, NULL AS value_type, NULL AS `value`, NULL AS source FROM DUAL WHERE FALSE;
    LEAVE proc;
  END IF;

  IF v_type = 5 THEN
    SET SESSION group_concat_max_len = @@max_allowed_packet;
    SET v_prefix = IF(p_config_path = '/', '/', CONCAT(p_config_path, '/'));

    CREATE TEMPORARY TABLE IF NOT EXISTS tmp_config_json (
      full_key    VARCHAR(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
      parent_key  VARCHAR(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL,
      depth       INT          NOT NULL,
      key_name    VARCHAR(200) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
      `type`      TINYINT      NOT NULL,
      `value`     LONGTEXT     CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL,
      ordinal     INT          NOT NULL,
      doc         LONGTEXT     CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL,
      PRIMARY KEY (full_key),
      INDEX (depth)
    );
    CREATE TEMPORARY TABLE IF NOT EXISTS tmp_config_json_agg (
      parent_key  VARCHAR(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL PRIMARY KEY,
      doc         LONGTEXT     CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL
    );
    DELETE FROM tmp_config_json;

    INSERT INTO tmp_config_json (full_key, parent_key, depth, key_name, `type`, `value`, ordinal)
    SELECT e.full_key, e.parent_key, e.depth, e.`key`, e.`type`, e.`value`, e.ordinal
    FROM  (SELECT k.*, ROW_NUMBER() OVER (PARTITION BY k.full_key ORDER BY k.config_server_id DESC) AS rn
           FROM   config_key_value AS k
           WHERE  k.config_server_id IN (0, v_id)
           AND    k.server_type = p_server_type
           AND    k.channel = v_chan
           AND    (k.full_key = p_config_path OR LEFT(k.full_key, CHAR_LENGTH(v_prefix)) = v_prefix)) AS e
    WHERE  e.rn = 1;

    SELECT MAX(depth), MIN(depth) INTO v_depth, v_min_depth FROM tmp_config_json;

    WHILE v_depth >= v_min_depth DO
      DELETE FROM tmp_config_json_agg;

      INSERT INTO tmp_config_json_agg (parent_key, doc)
      SELECT c.parent_key,
             CONCAT('{', GROUP_CONCAT(
                           CONCAT(JSON_QUOTE(c.key_name), ':',
                                  CASE c.`type`
                                    WHEN 5 THEN COALESCE(c.doc, '{}')
                                    WHEN 1 THEN JSON_QUOTE(COALESCE(c.`value`, ''))
                                    WHEN 0 THEN 'null'
                                    WHEN 6 THEN IF(COALESCE(p_reveal_secrets, FALSE), JSON_QUOTE(COALESCE(c.`value`, '')), 'null')
                                    ELSE COALESCE(c.`value`, 'null')
                                  END)
                           ORDER BY c.ordinal, c.full_key SEPARATOR ','), '}')
      FROM   tmp_config_json AS c
      WHERE  c.depth = v_depth + 1
      GROUP  BY c.parent_key;

      UPDATE tmp_config_json AS p
      LEFT   JOIN tmp_config_json_agg AS a ON a.parent_key = p.full_key
      SET    p.doc = COALESCE(a.doc, '{}')
      WHERE  p.depth = v_depth
      AND    p.`type` = 5;

      SET v_depth = v_depth - 1;
    END WHILE;

    SELECT doc INTO v_value FROM tmp_config_json WHERE full_key = p_config_path;
    SET SESSION group_concat_max_len = v_gc_len;
  ELSEIF v_type = 6 AND NOT COALESCE(p_reveal_secrets, FALSE) THEN
    SET v_value = NULL;   -- 비밀 값은 가린다
  END IF;

  SELECT v_chan AS channel, v_type_desc AS value_type, v_value AS `value`, v_source AS source;
END //
DELIMITER ;
