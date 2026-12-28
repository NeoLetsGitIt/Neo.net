-- [Model] 명세를 <폴더>/<DB 이름>.json 으로 저장   (SQL Server: dbo.uspExtractSchemaIntoXMLFile)
--   p_execute = false(기본) 면 psql 명령만 돌려준다 (파일이 psql 을 실행한 PC 에 생긴다. 다른 DB 도 가능 — 그 DB 에 이 함수들이 있어야 한다).
--   p_execute = true 면 이 DB 의 명세를 서버 폴더에 쓴다 (lo_export: superuser. 폴더는 usp_create_directory 의 명령으로 미리 만든다).
--   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_extract_schema_into_json_file(
  p_file_path     text,
  p_catalog_name  text    DEFAULT NULL,   -- NULL = 이 DB
  p_execute       boolean DEFAULT false
)
RETURNS TABLE (catalog_name text, file_name text, command text, executed boolean)
LANGUAGE plpgsql
AS $$
DECLARE
  v_catalog  text := coalesce(p_catalog_name, current_database());
  v_file     text := rtrim(btrim(p_file_path), '/\') || '/' || v_catalog || '.json';
  v_oid      oid;
BEGIN
  IF btrim(coalesce(p_file_path, '')) = '' OR strpos(v_file, '"') > 0 THEN
    RAISE EXCEPTION 'p_file_path(따옴표 없이) 가 필요합니다.' USING ERRCODE = 'CF002';
  ELSIF p_execute AND v_catalog <> current_database() THEN
    RAISE EXCEPTION '다른 DB 의 명세는 여기서 쓸 수 없습니다. 그 DB 에 접속하거나 돌려준 명령을 쓰세요: %', v_catalog USING ERRCODE = 'CF002';
  END IF;

  IF p_execute THEN
    v_oid := lo_from_bytea(0, convert_to(usp_get_schema_from_db()::text, 'UTF8'));
    PERFORM lo_export(v_oid, v_file);
    PERFORM lo_unlink(v_oid);
  END IF;

  RETURN QUERY SELECT v_catalog, v_file,
    format('psql -d "%s" -X -A -t -v ON_ERROR_STOP=1 -c "SET client_encoding = ''UTF8''" -c "SELECT %I.usp_get_schema_from_db()" -o "%s"', v_catalog, current_schema(), v_file), p_execute;
END;
$$;