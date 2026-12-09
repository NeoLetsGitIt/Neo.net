-- Modify "config_key_value" table
ALTER TABLE `config_key_value` DROP CONSTRAINT `ck_config_key_value_type`, ADD CONSTRAINT `ck_config_key_value_type` CHECK (`type` between 0 and 6), MODIFY COLUMN `type_desc` varchar(6) AS (case `type` when 0 then 'null' when 1 then 'string' when 2 then 'number' when 3 then 'bool' when 4 then 'list' when 5 then 'json' when 6 then 'secret' end) VIRTUAL;
