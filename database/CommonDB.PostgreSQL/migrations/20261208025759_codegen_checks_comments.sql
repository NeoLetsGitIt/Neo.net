-- Modify "config_key_value" table
ALTER TABLE "config_key_value" ADD CONSTRAINT "ck_config_key_value_depth" CHECK ((depth >= 0) AND (depth <= 255)), ADD CONSTRAINT "ck_config_key_value_server_type" CHECK ((server_type >= 0) AND (server_type <= 255));
-- Set comment to column: "channel" on table: "config_key_value"
COMMENT ON COLUMN "config_key_value"."channel" IS '설정 파일 구분 (예: config, config_system)';
-- Set comment to column: "server_type" on table: "config_server"
COMMENT ON COLUMN "config_server"."server_type" IS '응용 프로그램이 정하는 서버 종류 번호';
-- Modify "log_config_request" table
ALTER TABLE "log_config_request" ADD CONSTRAINT "ck_log_config_request_server_type" CHECK ((server_type >= 0) AND (server_type <= 255));
-- Set comment to table: "log_config_request"
COMMENT ON TABLE "log_config_request" IS '설정 조회/변경 요청 로그 (uspConfig* 호출마다 1행)';
-- Set comment to column: "value" on table: "log_config_request"
COMMENT ON COLUMN "log_config_request"."value" IS '변경 계열(ImportJson / SetValue / DeleteLocal)에서만 남긴다';
