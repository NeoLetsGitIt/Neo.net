-- Modify "config_key_value" table
ALTER TABLE "config_key_value" DROP CONSTRAINT "ck_config_key_value_type", ADD CONSTRAINT "ck_config_key_value_type" CHECK ((type >= 0) AND (type <= 6)), ALTER COLUMN "type_desc" SET EXPRESSION AS (
CASE type
    WHEN 0 THEN 'null'::text
    WHEN 1 THEN 'string'::text
    WHEN 2 THEN 'number'::text
    WHEN 3 THEN 'bool'::text
    WHEN 4 THEN 'list'::text
    WHEN 5 THEN 'json'::text
    WHEN 6 THEN 'secret'::text
    ELSE NULL::text
END);
