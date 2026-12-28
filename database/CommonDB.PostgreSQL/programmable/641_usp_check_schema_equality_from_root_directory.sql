-- [Model] 서버 폴더의 <DB 이름>.json 과 이 DB 비교   (SQL Server: dbo.uspCheckSchemaEqualityFromRootDirectory)
--   PostgreSQL 은 접속한 DB 만 비교한다.   mismatch_count = NULL 이면 파일을 읽지 못한 것이다.
CREATE OR REPLACE FUNCTION usp_check_schema_equality_from_root_directory(p_file_path text)
RETURNS TABLE (catalog_name text, mismatch_count bigint)
LANGUAGE plpgsql
AS $$
DECLARE
  v_source  json := usp_get_json_from_file(current_database() || '.json', p_file_path);
BEGIN
  RETURN QUERY SELECT current_database()::text,
    CASE WHEN v_source IS NOT NULL THEN (SELECT sum(c.mismatch_count)::bigint FROM usp_check_schema_equality_between_json_and_catalog(v_source) AS c) END;
END;
$$;