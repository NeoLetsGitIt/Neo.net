-- [Model] 모델 폴더와 비교   (SQL Server: dbo.uspCheckSchemaWithModelFolder — DB 목록을 받는 것 말고는 between_two_directories 와 같다)
CREATE OR REPLACE FUNCTION usp_check_schema_with_model_folder(
  p_source_directory_name    text,
  p_target_directory_name    text,
  p_path_of_two_directories  text,
  p_catalogs                 text[] DEFAULT NULL
)
RETURNS TABLE (catalog_name text, mismatch_count bigint)
LANGUAGE sql
AS $$
  SELECT * FROM usp_check_schema_equality_between_two_directories(p_source_directory_name, p_target_directory_name, p_path_of_two_directories, p_catalogs);
$$;