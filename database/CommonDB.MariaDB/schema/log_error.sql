-- [System] 오류 로그 (usp_log_error_handle 이 쓴다)   (SQL Server: dbo.LogError)
CREATE TABLE log_error (
  error_log_id       BIGINT        NOT NULL AUTO_INCREMENT,
  error_time         DATETIME(3)   NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  user_name          VARCHAR(288)  NOT NULL,
  error_number       INT           NOT NULL,
  sql_state          VARCHAR(5)    NOT NULL,
  error_procedure    VARCHAR(128)  NULL,
  error_message      TEXT          NOT NULL,
  root_error_log_id  BIGINT        NULL COMMENT '중첩 호출에서 처음 남긴 로그의 ID (자기 자신이면 최초 오류)',
  CONSTRAINT pk_log_error PRIMARY KEY (error_log_id),
  INDEX ix_log_error_error_time (error_time)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci
  COMMENT = '오류 로그 (usp_log_error_handle 이 쓴다)';