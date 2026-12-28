-- [Model] 여러 DB 의 명세를 한 폴더에 저장하는 명령 목록   (SQL Server: dbo.uspExtractSchemaAllIntoDirectory)
--   첫 행은 폴더를 만드는 명령, 나머지는 DB 마다 한 행. p_execute = true 면 이 DB 의 파일만 서버에 직접 쓴다 (나머지는 명령으로).
CREATE OR REPLACE FUNCTION usp_extract_schema_all_into_directory(
  p_file_path  text,
  p_catalogs   text[]  DEFAULT NULL,      -- NULL = 접속할 수 있는 모든 DB
  p_execute    boolean DEFAULT false
)
RETURNS TABLE (catalog_name text, file_name text, command text, executed boolean)
LANGUAGE plpgsql
AS $$
BEGIN
  RETURN QUERY SELECT NULL::text, p_file_path, format('mkdir "%s"', p_file_path), false;
  RETURN QUERY
  SELECT x.*
  FROM   pg_database AS d
  CROSS  JOIN LATERAL usp_extract_schema_into_json_file(p_file_path, d.datname::text, p_execute AND d.datname = current_database()) AS x
  WHERE  d.datallowconn AND NOT d.datistemplate AND (p_catalogs IS NULL OR d.datname = ANY (p_catalogs))
  ORDER  BY d.datname;
END;
$$;