-- [Model] 서버의 명세 파일 두 개 비교   (SQL Server: dbo.uspCheckSchemaEqualityWithXMLFiles)
--   mismatch_count = NULL 이면 파일을 읽지 못한 것이다.   예: usp_check_schema_equality_with_json_files('source/game.json', 'target/game.json', '/data/schema')
CREATE OR REPLACE FUNCTION usp_check_schema_equality_with_json_files(
  p_json_file1      text,
  p_json_file2      text,
  p_file_path_root  text
)
RETURNS TABLE (mismatch_count bigint, schema_source json, schema_target json)
LANGUAGE plpgsql
AS $$
DECLARE
  v_source  json := usp_get_json_from_file(p_json_file1, p_file_path_root);
  v_target  json := usp_get_json_from_file(p_json_file2, p_file_path_root);
BEGIN
  RETURN QUERY SELECT CASE WHEN v_source IS NOT NULL AND v_target IS NOT NULL
                           THEN (SELECT sum(c.mismatch_count)::bigint FROM usp_check_schema_equality_by_json(v_source, v_target) AS c) END, v_source, v_target;
END;
$$;