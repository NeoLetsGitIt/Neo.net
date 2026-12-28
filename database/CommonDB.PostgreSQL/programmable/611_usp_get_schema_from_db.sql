-- [Model] 이 DB 의 전체 명세 문서(JSON)   (SQL Server: dbo.uspGetSchemaFromDB — XML 대신 JSON)
--   { "catalog": DB 이름, "engine": "PostgreSQL", "TABLE_LIST": [...], "TABLE_COLUMN_LIST": [...], ... }
--   PostgreSQL 함수는 접속한 DB 만 볼 수 있다. 다른 DB 는 그 DB 에 접속해서 부른다.
CREATE OR REPLACE FUNCTION usp_get_schema_from_db()
RETURNS json
LANGUAGE sql
STABLE
AS $$
  SELECT ('{"catalog":' || to_json(current_database()::text) || ',"engine":"PostgreSQL",'
          || string_agg(to_json(t.type_name || '_LIST')::text || ':' || usp_get_schema_object_by_type(t.object_type), ',' ORDER BY t.object_type) || '}')::json
  FROM   ufn_schema_object_type() AS t;
$$;