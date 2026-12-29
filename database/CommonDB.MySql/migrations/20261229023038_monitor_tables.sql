-- Create "log_health_check" table
CREATE TABLE `log_health_check` (
  `health_check_id` bigint NOT NULL AUTO_INCREMENT,
  `run_id` char(36) NOT NULL,
  `check_time` datetime(3) NOT NULL,
  `server_name` varchar(300) NOT NULL,
  `check_code` varchar(20) NOT NULL,
  `target_name` varchar(500) NOT NULL,
  `severity` smallint NOT NULL COMMENT "0 = 정상, 1 = 주의, 2 = 위험",
  `verdict` text NOT NULL,
  `value` decimal(18,2) NULL COMMENT "판정 근거 값 (CONNECTION · AUTO_INC = %, REPLICATION · LONG_XACT = 분, PURGE · JOB · SUSPECT_PAGE · MAINT = 건수)",
  PRIMARY KEY (`health_check_id`),
  INDEX `ix_log_health_check_check_time` (`check_time`),
  INDEX `ix_log_health_check_run_id` (`run_id`)
) CHARSET utf8mb4 COLLATE utf8mb4_0900_ai_ci COMMENT "서버 상태 점검 결과 (한 번에 점검한 행은 run_id 가 같다. 시각은 UTC)";
