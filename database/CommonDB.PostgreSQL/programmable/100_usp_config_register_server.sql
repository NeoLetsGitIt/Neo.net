-- [Config] 서버 등록 (있으면 server_no 만 갱신) → config_server_id   (SQL Server: dbo.uspConfigRegisterServer)
--   usp_config_import_json / usp_config_set_value 가 처음 보는 호스트에 지역 값을 쓸 때 자동으로 부른다.
--   UPDLOCK/HOLDLOCK + UPDATE→INSERT 대신 INSERT ... ON CONFLICT 한 문장 (동시 등록에도 안전).
--   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_config_register_server(
  p_host_name    text,
  p_server_type  integer,
  p_server_no    integer DEFAULT NULL
)
RETURNS integer
LANGUAGE plpgsql
AS $$
DECLARE
  v_id  integer;
BEGIN
  p_host_name := btrim(p_host_name);

  IF coalesce(p_host_name, '') IN ('', '*') OR p_server_type IS NULL OR p_server_type NOT BETWEEN 0 AND 255 THEN
    RAISE EXCEPTION 'p_host_name(전역을 뜻하는 * 제외)과 p_server_type(0~255) 이 필요합니다.'
      USING ERRCODE = 'CF002';
  END IF;

  INSERT INTO config_server AS s (server_type, host_name, server_no)
  VALUES (p_server_type, p_host_name, p_server_no)
  ON CONFLICT (host_name, server_type)
  DO UPDATE SET server_no   = coalesce(EXCLUDED.server_no, s.server_no),
                row_version = s.row_version + CASE WHEN coalesce(EXCLUDED.server_no, s.server_no) IS DISTINCT FROM s.server_no THEN 1 ELSE 0 END   -- 바뀔 때만 동시성 토큰을 올린다
  RETURNING s.config_server_id INTO v_id;

  RETURN v_id;
END;
$$;

/* TEST CODE
SELECT usp_config_register_server('game-01', 1, 101);
*/
