-- [Config] 서버별 지역 값 삭제 (→ 전역 값으로 되돌림)   (SQL Server: dbo.uspConfigDeleteLocal)
--   p_config_path NULL / '/' 이면 그 서버의 지역 값 전부, 아니면 그 경로와 하위 경로만 지운다.
--   오류: CF002 잘못된 인자, CF003 등록되지 않은 호스트
CREATE OR REPLACE FUNCTION usp_config_delete_local(
  p_host_name    text,
  p_server_type  integer DEFAULT NULL,   -- NULL = 호스트가 한 종류로만 등록되어 있을 때 그 종류
  p_config_path  text    DEFAULT NULL,   -- NULL / '/' = 전체
  p_channel      text    DEFAULT NULL    -- NULL = 모든 채널
)
RETURNS TABLE (config_server_id integer, server_type integer, deleted_nodes integer)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_cnt      integer;
  v_id       integer;
  v_type     integer;
  v_deleted  integer;
BEGIN
  IF coalesce(btrim(p_host_name), '') IN ('', '*') OR (p_config_path IS NOT NULL AND left(p_config_path, 1) <> '/') THEN
    RAISE EXCEPTION 'p_host_name(전역 * 제외)이 필요하고 p_config_path 는 ''/'' 로 시작해야 합니다.' USING ERRCODE = 'CF002';
  END IF;

  SELECT count(*), max(s.config_server_id), coalesce(p_server_type, max(s.server_type))
  INTO   v_cnt, v_id, v_type
  FROM   ufn_config_server(p_host_name, p_server_type) AS s;

  IF v_cnt = 0 THEN
    RAISE EXCEPTION '등록되지 않은 호스트입니다: %', p_host_name USING ERRCODE = 'CF003';
  END IF;
  IF v_cnt > 1 THEN
    RAISE EXCEPTION '호스트가 여러 서버 종류로 등록되어 있습니다. p_server_type 을 지정하세요: %', p_host_name USING ERRCODE = 'CF002';
  END IF;

  p_config_path := nullif(p_config_path, '/');

  DELETE FROM config_key_value AS k
  WHERE  k.config_server_id = v_id
  AND    k.server_type = v_type
  AND    (p_channel IS NULL OR k.channel = p_channel)
  AND    (p_config_path IS NULL
          OR k.full_key = p_config_path
          OR left(k.full_key, length(p_config_path) + 1) = p_config_path || '/');
  GET DIAGNOSTICS v_deleted = ROW_COUNT;

  INSERT INTO log_config_request (config_server_id, server_type, channel, config_path, procedure_name, value)
  VALUES (v_id, v_type, p_channel, coalesce(p_config_path, '/'), 'usp_config_delete_local', 'deleted ' || v_deleted);

  RETURN QUERY SELECT v_id, v_type, v_deleted;
END;
$$;

/* TEST CODE
SELECT * FROM usp_config_delete_local('game-01', 1, '/db');
*/
