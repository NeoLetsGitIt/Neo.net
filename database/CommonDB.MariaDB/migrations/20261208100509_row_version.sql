-- Modify "config_server" table
ALTER TABLE `config_server` ADD COLUMN `row_version` bigint NOT NULL DEFAULT 1 COMMENT "동시성 토큰 — 수정할 때마다 바뀐다. API 는 ETag / If-Match 로 주고받는다.";
