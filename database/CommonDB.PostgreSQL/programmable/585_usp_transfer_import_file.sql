-- [Transfer] 서버에 있는 이전 데이터 파일(JSON 문서)을 읽어 transfer_data 에 저장   (SQL Server: dbo.uspTransferImportFile)
--   저장한 뒤 usp_transfer_import(p_transfer_no) 로 가져온다. 앞의 BOM 은 무시한다. 권한: superuser 또는 pg_read_server_files + pg_read_binary_file 실행 권한.
--   PostgreSQL 은 UTF-16 을 읽지 못한다 — SQL Server 의 bcp -w 파일은 UTF-8 로 바꿔서 준다.
--   오류: CF002 잘못된 인자 / JSON 아님, CF004 이미 저장된 transfer_no
CREATE OR REPLACE FUNCTION usp_transfer_import_file(
  p_transfer_no    bigint,
  p_file_path      text,
  p_file_encoding  text    DEFAULT 'UTF8',   -- PostgreSQL 인코딩 이름 (UTF8, UHC ...)
  p_rule_set       text    DEFAULT NULL,     -- 기록용
  p_overwrite      boolean DEFAULT false
)
RETURNS TABLE (transfer_no bigint, replaced_rows bigint, tables bigint, total_rows bigint)
LANGUAGE plpgsql
AS $$
DECLARE
  v_blob  bytea;
  v_json  text;
BEGIN
  IF p_transfer_no IS NULL OR btrim(coalesce(p_file_path, '')) = '' THEN
    RAISE EXCEPTION 'p_transfer_no 와 p_file_path 가 필요합니다.' USING ERRCODE = 'CF002';
  END IF;

  v_blob := pg_read_binary_file(btrim(p_file_path));
  IF substr(v_blob, 1, 2) IN ('\xfffe'::bytea, '\xfeff'::bytea) THEN
    RAISE EXCEPTION 'UTF-16 파일은 읽을 수 없습니다. UTF-8 로 바꿔 주세요: %', p_file_path USING ERRCODE = 'CF002';
  END IF;
  v_json := convert_from(CASE WHEN substr(v_blob, 1, 3) = '\xefbbbf'::bytea THEN substr(v_blob, 4) ELSE v_blob END, p_file_encoding);
  IF NOT v_json IS JSON THEN
    RAISE EXCEPTION '파일 내용이 JSON 이 아닙니다 (인코딩 확인: %): %', p_file_encoding, left(v_json, 100) USING ERRCODE = 'CF002';
  END IF;

  RETURN QUERY SELECT * FROM usp_transfer_save_data(p_transfer_no, v_json::json, p_rule_set, p_overwrite);
END;
$$;
