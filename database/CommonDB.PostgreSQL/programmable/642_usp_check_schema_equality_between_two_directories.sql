-- [Model] 서버의 두 폴더에 있는 같은 이름의 명세 파일 비교   (SQL Server: dbo.uspCheckSchemaEqualityBetweenTwoDirectories)
--   mismatch_count = NULL 이면 한쪽 파일을 읽지 못한 것이다.
CREATE OR REPLACE FUNCTION usp_check_schema_equality_between_two_directories(
  p_source_directory_name    text,
  p_target_directory_name    text,
  p_path_of_two_directories  text,
  p_catalogs                 text[] DEFAULT NULL     -- NULL = 원본 폴더의 *.json 전부
)
RETURNS TABLE (catalog_name text, mismatch_count bigint)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY
  SELECT n.name, c.mismatch_count
  FROM  (SELECT unnest(p_catalogs) AS name
         UNION
         SELECT left(f.name, -5) FROM pg_ls_dir(rtrim(p_path_of_two_directories, '/\') || '/' || p_source_directory_name) AS f(name) WHERE p_catalogs IS NULL AND f.name LIKE '%.json') AS n
  CROSS  JOIN LATERAL usp_check_schema_equality_with_json_files(p_source_directory_name || '/' || n.name || '.json', p_target_directory_name || '/' || n.name || '.json', p_path_of_two_directories) AS c
  ORDER  BY n.name;
END;
$$;