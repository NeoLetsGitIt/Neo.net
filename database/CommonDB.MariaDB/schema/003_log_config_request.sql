-- [Config] 설정 조회/변경 요청 로그   (SQL Server: dbo.LogConfigRequest)
--   login_name / client_host 는 프로시저가 USER() 로 채운다 (기본값 식에 사용자 함수를 쓰지 않는다).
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
