-- [Maintenance] 유지보수 작업 실행 로그 (usp_maint_run_queue 가 실행한 명령 1건당 1행)   (SQL Server: dbo.LogMaintenance)
CREATE TABLE log_maintenance (
  maintenance_log_id  BIGINT        NOT NULL AUTO_INCREMENT,
  run_id              CHAR(36)      NOT NULL,
  procedure_name      VARCHAR(128)  NOT NULL,
  database_name       VARCHAR(64)   NOT NULL,
  object_name         VARCHAR(300)  NULL,
  `action`            VARCHAR(40)   NOT NULL,
  detail              TEXT          NULL,
  command             TEXT          NOT NULL,
  start_time          DATETIME(3)   NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  end_time            DATETIME(3)   NULL,
  `status`            VARCHAR(20)   NOT NULL,
  sql_state           VARCHAR(5)    NULL,
  error_message       TEXT          NULL,
  login_name          VARCHAR(288)  NOT NULL,
  CONSTRAINT pk_log_maintenance PRIMARY KEY (maintenance_log_id),
  INDEX ix_log_maintenance_start_time (start_time),
  INDEX ix_log_maintenance_run_id (run_id)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci
  COMMENT = '유지보수 작업 실행 로그 (같은 호출에서 실행된 명령은 run_id 가 같다)';