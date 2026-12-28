-- Create "log_error" table
CREATE TABLE `log_error` (
  `error_log_id` bigint NOT NULL AUTO_INCREMENT,
  `error_time` datetime(3) NOT NULL DEFAULT (utc_timestamp(3)),
  `user_name` varchar(288) NOT NULL,
  `error_number` int NOT NULL,
  `sql_state` varchar(5) NOT NULL,
  `error_procedure` varchar(128) NULL,
  `error_message` text NOT NULL,
  `root_error_log_id` bigint NULL COMMENT "중첩 호출에서 처음 남긴 로그의 ID (자기 자신이면 최초 오류)",
  PRIMARY KEY (`error_log_id`),
  INDEX `ix_log_error_error_time` (`error_time`)
) CHARSET utf8mb4 COLLATE utf8mb4_0900_ai_ci COMMENT "오류 로그 (usp_log_error_handle 이 쓴다)";
-- Create "log_maintenance" table
CREATE TABLE `log_maintenance` (
  `maintenance_log_id` bigint NOT NULL AUTO_INCREMENT,
  `run_id` char(36) NOT NULL,
  `procedure_name` varchar(128) NOT NULL,
  `database_name` varchar(64) NOT NULL,
  `object_name` varchar(300) NULL,
  `action` varchar(40) NOT NULL,
  `detail` text NULL,
  `command` text NOT NULL,
  `start_time` datetime(3) NOT NULL DEFAULT (utc_timestamp(3)),
  `end_time` datetime(3) NULL,
  `status` varchar(20) NOT NULL,
  `sql_state` varchar(5) NULL,
  `error_message` text NULL,
  `login_name` varchar(288) NOT NULL,
  PRIMARY KEY (`maintenance_log_id`),
  INDEX `ix_log_maintenance_run_id` (`run_id`),
  INDEX `ix_log_maintenance_start_time` (`start_time`)
) CHARSET utf8mb4 COLLATE utf8mb4_0900_ai_ci COMMENT "유지보수 작업 실행 로그 (같은 호출에서 실행된 명령은 run_id 가 같다)";
-- Create "transfer_data" table
CREATE TABLE `transfer_data` (
  `transfer_no` bigint NOT NULL,
  `seq_no` int NOT NULL,
  `rule_set` varchar(100) NULL,
  `data_key` varchar(300) NOT NULL,
  `row_count` int NOT NULL,
  `json_data` longtext NOT NULL COMMENT "행 배열 [ {...}, ... ]",
  `registered` datetime(3) NOT NULL DEFAULT (utc_timestamp(3)),
  `registered_by` varchar(288) NOT NULL,
  PRIMARY KEY (`transfer_no`, `seq_no`),
  INDEX `ix_transfer_data_registered` (`registered`)
) CHARSET utf8mb4 COLLATE utf8mb4_0900_ai_ci COMMENT "내보낸 이전 데이터 (보존 기간 정리는 usp_maint_cleanup_history)";
-- Create "transfer_meta_data" table
CREATE TABLE `transfer_meta_data` (
  `rule_set` varchar(100) NOT NULL,
  `process_idx` int NOT NULL,
  `data_key` varchar(64) NOT NULL COMMENT "테이블 이름",
  `execute_type` varchar(30) NOT NULL,
  `key_column` varchar(64) NULL,
  `reffer_table` varchar(64) NULL,
  `process_level` int NOT NULL,
  `query_export` longtext NULL,
  `query_reffer` longtext NULL,
  `query_import` longtext NULL,
  `query_import_check` longtext NULL,
  `query_clean` longtext NULL,
  `query_clean_check` longtext NULL,
  `built_time` datetime(3) NOT NULL DEFAULT (utc_timestamp(3)),
  `built_by` varchar(288) NOT NULL,
  PRIMARY KEY (`rule_set`, `process_idx`)
) CHARSET utf8mb4 COLLATE utf8mb4_0900_ai_ci COMMENT "이전 규칙으로 생성한 쿼리 (process_idx 순서로 실행)";
-- Create "transfer_rule" table
CREATE TABLE `transfer_rule` (
  `rule_id` int NOT NULL AUTO_INCREMENT,
  `rule_set` varchar(100) NOT NULL,
  `table_name` varchar(64) NOT NULL,
  `execute_type` varchar(30) NOT NULL,
  `key_column` varchar(64) NULL,
  `where_and` varchar(2000) NULL,
  `replace_list` varchar(2000) NULL,
  `merge_list` varchar(2000) NULL,
  `merge_on` varchar(2000) NULL,
  `init_list` varchar(2000) NULL,
  `reffer_to` varchar(64) NULL,
  `owner_column` varchar(64) NULL,
  `description` varchar(500) NULL,
  `updated` datetime(3) NOT NULL DEFAULT (utc_timestamp(3)),
  `updated_by` varchar(288) NOT NULL,
  PRIMARY KEY (`rule_id`),
  INDEX `ix_transfer_rule_rule_set` (`rule_set`),
  CONSTRAINT `ck_transfer_rule_execute_type` CHECK (`execute_type` in (_utf8mb4'INSERT-BY-KEY',_utf8mb4'INSERT-BY-OWNER',_utf8mb4'INSERT-BY-REFERRING',_utf8mb4'MERGE',_utf8mb4'DELETE',_utf8mb4'EXCLUDE'))
) CHARSET utf8mb4 COLLATE utf8mb4_0900_ai_ci COMMENT "데이터 이전 규칙 (usp_transfer_import_rule 로 등록)";
