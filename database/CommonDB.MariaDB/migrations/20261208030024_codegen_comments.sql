-- Modify "config_key_value" table
ALTER TABLE `config_key_value` COMMENT "설정 노드. JSON 을 경로(full_key) 단위로 펼쳐 저장. config_server_id 0 = 전역, 그 외 = 서버별 지역 값(전역을 덮음).", MODIFY COLUMN `channel` varchar(100) NOT NULL DEFAULT '' COMMENT "설정 파일 구분 (예: config, config_system)";
-- Modify "config_server" table
ALTER TABLE `config_server` MODIFY COLUMN `server_type` tinyint unsigned NOT NULL COMMENT "응용 프로그램이 정하는 서버 종류 번호";
-- Modify "log_config_request" table
ALTER TABLE `log_config_request` COMMENT "설정 조회/변경 요청 로그 (uspConfig* 호출마다 1행)", MODIFY COLUMN `value` longtext NULL COMMENT "변경 계열(ImportJson / SetValue / DeleteLocal)에서만 남긴다";
