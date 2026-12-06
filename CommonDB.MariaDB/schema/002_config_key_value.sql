-- [Config] 설정 노드 (JSON 을 경로 단위로 펼쳐 저장)   (SQL Server: dbo.ConfigKeyValue)
--   한 JSON 문서 = (config_server_id, server_type, channel) 하나.
--   노드는 경로(full_key)로 식별한다:  {"db":{"port":3306}}  →  '/', '/db'(json), '/db/port'(number)
--   config_server_id = 0 은 전역, 그 외는 해당 서버의 지역 값 (같은 경로면 지역 우선).
--   type : 0 null, 1 string, 2 number, 3 bool, 4 list(JSON 배열 원문), 5 json(객체 - value 는 NULL)
--   키는 대소문자를 구분한다 (utf8mb4_bin = SQL Server 의 BIN2).
--   경로는 500자까지 (SQL Server 는 700): InnoDB 인덱스 키 3072 바이트 제한 (utf8mb4 = 글자당 4바이트).
CREATE TABLE config_key_value (
  node_id           INT               NOT NULL AUTO_INCREMENT,
  config_server_id  INT               NOT NULL,
  server_type       TINYINT UNSIGNED  NOT NULL,
  channel           VARCHAR(100)      NOT NULL DEFAULT '',
  full_key          VARCHAR(500)      CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
  parent_key        VARCHAR(500)      CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL,
  depth             TINYINT UNSIGNED  NOT NULL,
  `key`             VARCHAR(200)      CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
  `type`            TINYINT UNSIGNED  NOT NULL,
  type_desc         VARCHAR(6)        GENERATED ALWAYS AS (
                      CASE `type` WHEN 0 THEN 'null' WHEN 1 THEN 'string' WHEN 2 THEN 'number'
                                  WHEN 3 THEN 'bool' WHEN 4 THEN 'list' WHEN 5 THEN 'json' END) VIRTUAL,
  `value`           LONGTEXT          NULL,
  ordinal           INT               NOT NULL,
  updated           DATETIME(3)       NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  updated_by        VARCHAR(288)      NOT NULL,
  CONSTRAINT pk_config_key_value PRIMARY KEY (node_id),
  CONSTRAINT ux_config_key_value_full_key UNIQUE (config_server_id, server_type, channel, full_key),
  CONSTRAINT ck_config_key_value_type CHECK (`type` BETWEEN 0 AND 5),
  INDEX ix_config_key_value_parent_key (server_type, channel, parent_key, config_server_id)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci
  COMMENT = '설정 노드. JSON 을 경로(full_key) 단위로 펼쳐 저장. config_server_id 0 = 전역, 그 외 = 서버별 지역 값.';
