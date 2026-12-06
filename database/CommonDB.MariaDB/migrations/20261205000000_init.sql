-- 초기 스키마 (손으로 만든 기준선). 이후 변경은 atlas migrate diff <이름> --env dev 로 만든다.

-- 데이터베이스 기본 문자셋: 프로시저 인자·변수가 이 문자셋을 따른다 (MariaDB 11.4 이하 서버 기본값은 latin1).
ALTER DATABASE CHARACTER SET utf8mb4 COLLATE utf8mb4_uca1400_ai_ci;

CREATE TABLE config_server (
  config_server_id  INT               NOT NULL AUTO_INCREMENT,
  server_type       TINYINT UNSIGNED  NOT NULL,
  host_name         VARCHAR(100)      NOT NULL,
  server_no         INT               NULL,
  registered_time   DATETIME          NOT NULL DEFAULT CURRENT_TIMESTAMP,
  CONSTRAINT pk_config_server PRIMARY KEY (config_server_id),
  CONSTRAINT ux_config_server_host_name_server_type UNIQUE (host_name, server_type)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci
  COMMENT = '설정을 받는 서버. config_server_id 0(전역)은 예약 값이라 행이 없다.';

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

CREATE TABLE log_config_request (
  log_id            BIGINT            NOT NULL AUTO_INCREMENT,
  config_server_id  INT               NULL,
  server_type       TINYINT UNSIGNED  NULL,
  channel           VARCHAR(100)      NULL,
  config_path       VARCHAR(500)      NULL,
  procedure_name    VARCHAR(64)       NOT NULL,
  login_name        VARCHAR(288)      NOT NULL,
  client_host       VARCHAR(255)      NULL,
  `value`           LONGTEXT          NULL,
  requested_at      DATETIME(3)       NOT NULL DEFAULT CURRENT_TIMESTAMP(3),
  CONSTRAINT pk_log_config_request PRIMARY KEY (log_id),
  INDEX ix_log_config_request_requested_at (requested_at)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci;

