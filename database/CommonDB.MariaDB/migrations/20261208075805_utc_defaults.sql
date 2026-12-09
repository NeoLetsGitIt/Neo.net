-- Modify "config_key_value" table
ALTER TABLE `config_key_value` MODIFY COLUMN `updated` datetime(3) NOT NULL DEFAULT (utc_timestamp(3));
-- Modify "config_server" table
ALTER TABLE `config_server` MODIFY COLUMN `registered_time` datetime NOT NULL DEFAULT (utc_timestamp());
-- Modify "log_config_request" table
ALTER TABLE `log_config_request` MODIFY COLUMN `requested_at` datetime(3) NOT NULL DEFAULT (utc_timestamp(3));
