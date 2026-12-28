-- [Transfer] 저장된 이전 데이터를 파일로 쓴다 (UTF-8)   (SQL Server: dbo.uspTransferExportFile)
--   먼저 usp_transfer_export(p_transfer_no => ..) 로 데이터를 저장해 두어야 한다. 파일은 usp_transfer_import_file 로 읽는다.
--   p_execute = false(기본) 면 실행할 psql 명령만 돌려준다 (파일이 psql 을 실행한 PC 에 생긴다).
--   p_execute = true 면 서버의 p_file_path 에 쓴다 (lo_export: superuser, 서버 계정이 쓸 수 있는 경로).   오류: CF002 잘못된 인자, CF003 데이터 없음
CREATE OR REPLACE FUNCTION usp_transfer_export_file(
  p_transfer_no  bigint,
  p_file_path    text,
  p_execute      boolean DEFAULT false
)
RETURNS TABLE (transfer_no bigint, file_path text, command text, executed boolean)
LANGUAGE plpgsql
AS $$
DECLARE
  v_path  text := btrim(p_file_path);
  v_oid   oid;
BEGIN
  IF p_transfer_no IS NULL OR coalesce(v_path, '') = '' OR strpos(v_path, '"') > 0 THEN
    RAISE EXCEPTION 'p_transfer_no 와 p_file_path(따옴표 없이) 가 필요합니다.' USING ERRCODE = 'CF002';
  END IF;
  IF NOT EXISTS (SELECT 1 FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no) THEN
    RAISE EXCEPTION '저장된 이전 데이터가 없습니다: transfer_no %', p_transfer_no USING ERRCODE = 'CF003';
  END IF;

  IF p_execute THEN
    v_oid := lo_from_bytea(0, (SELECT convert_to(g.json_data::text, 'UTF8') FROM usp_transfer_get_data(p_transfer_no) AS g));
    PERFORM lo_export(v_oid, v_path);
    PERFORM lo_unlink(v_oid);
  END IF;

  RETURN QUERY SELECT p_transfer_no, v_path,
    format('psql -d "%s" -X -A -t -v ON_ERROR_STOP=1 -c "SET client_encoding = ''UTF8''" -c "SELECT json_data FROM %I.usp_transfer_get_data(%s)" -o "%s"', current_database(), current_schema(), p_transfer_no, v_path), p_execute;
END;
$$;