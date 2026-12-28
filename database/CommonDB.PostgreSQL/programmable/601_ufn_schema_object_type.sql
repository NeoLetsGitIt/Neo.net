-- [Model] 명세 문서의 개체 종류 (번호는 SQL Server 판 uspGetSchemaObjectByType 과 같다)
--   16 은 SQL Server 의 XML_SCHEMA_COLLECTION 자리다. PostgreSQL 에는 없어서 EXTENSION 으로 쓴다.
CREATE OR REPLACE FUNCTION ufn_schema_object_type()
RETURNS TABLE (object_type integer, type_name text, key_columns text[])
LANGUAGE sql
IMMUTABLE
AS $$
  VALUES ( 1, 'TABLE',            ARRAY['schema_name', 'table_name']),
         ( 2, 'TABLE_COLUMN',     ARRAY['schema_name', 'table_name', 'col_name']),
         ( 3, 'INDEX',            ARRAY['schema_name', 'table_name', 'index_name']),
         ( 4, 'INDEX_COLUMN',     ARRAY['schema_name', 'table_name', 'index_name', 'index_column_id']),
         ( 5, 'TYPE',             ARRAY['schema_name', 'type_name']),
         ( 6, 'TYPE_COLUMN',      ARRAY['schema_name', 'type_name', 'column_name']),
         ( 7, 'PROCEDURE',        ARRAY['schema_name', 'procedure_name', 'arguments']),
         ( 8, 'FUNCTION',         ARRAY['schema_name', 'function_name', 'arguments']),
         ( 9, 'SEQUENCE',         ARRAY['schema_name', 'sequence_name']),
         (10, 'TRIGGER',          ARRAY['parent_schema_name', 'parent_name', 'trigger_name']),
         (11, 'SCHEMA',           ARRAY['schema_name']),
         (12, 'ALIAS_TYPE',       ARRAY['schema_name', 'type_name']),
         (13, 'VIEW',             ARRAY['schema_name', 'view_name']),
         (14, 'FOREIGN_KEY',      ARRAY['schema_name', 'table_name', 'fk_name']),
         (15, 'CHECK_CONSTRAINT', ARRAY['schema_name', 'table_name', 'constraint_name']),
         (16, 'EXTENSION',        ARRAY['extension_name']),
         (17, 'DATABASE_TRIGGER', ARRAY['trigger_name']);
$$;