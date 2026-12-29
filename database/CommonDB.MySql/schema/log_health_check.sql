-- [Monitor] 서버 상태 점검 결과 (usp_mon_collect_health 가 점검 항목 · 대상마다 1행)   (SQL Server: dbo.LogHealthCheck)
CREATE TABLE log_health_check (
  health_check_id  BIGINT         NOT NULL AUTO_INCREMENT,
  run_id           CHAR(36)       NOT NULL,
  check_time       DATETIME(3)    NOT NULL,
  server_name      VARCHAR(300)   NOT NULL,
  check_code       VARCHAR(20)    NOT NULL,
  target_name      VARCHAR(500)   NOT NULL,
  severity         SMALLINT       NOT NULL COMMENT '0 = 정상, 1 = 주의, 2 = 위험',
  verdict          TEXT           NOT NULL,
  `value`          DECIMAL(18,2)  NULL COMMENT '판정 근거 값 (CONNECTION · AUTO_INC = %, REPLICATION · LONG_XACT = 분, PURGE · JOB · SUSPECT_PAGE · MAINT = 건수)',
  CONSTRAINT pk_log_health_check PRIMARY KEY (health_check_id),
  INDEX ix_log_health_check_check_time (check_time),
  INDEX ix_log_health_check_run_id (run_id)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci
  COMMENT = '서버 상태 점검 결과 (한 번에 점검한 행은 run_id 가 같다. 시각은 UTC)';
