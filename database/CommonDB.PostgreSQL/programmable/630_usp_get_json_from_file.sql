-- [Model] 서버에 있는 명세 파일(UTF-8 JSON)을 읽는다   (SQL Server: dbo.uspGetXmlFromFile)
--   읽지 못하면 WARNING 을 내고 NULL 을 돌려준다. 권한: superuser 또는 pg_read_server_files + pg_read_binary_file 실행 권한.
CREATE OR REPLACE FUNCTION usp_get_json_from_file(
  p_file_name  text,
  p_file_path  text
)
RETURNS json
LANGUAGE plpgsql
AS $$
DECLARE
  v_blob  bytea;
BEGIN
  v_blob := pg_read_binary_file(rtrim(p_file_path, '/\') || '/' || p_file_name);
  RETURN convert_from(CASE WHEN substr(v_blob, 1, 3) = '\xefbbbf'::bytea THEN substr(v_blob, 4) ELSE v_blob END, 'UTF8')::json;
EXCEPTION WHEN OTHERS THEN
  RAISE WARNING '파일을 읽지 못했습니다 (%/%): %', p_file_path, p_file_name, SQLERRM;
  RETURN NULL;
END;
$$;