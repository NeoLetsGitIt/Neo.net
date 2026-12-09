-- [Config] 경로 아래 설정 목록 조회 (서버에 적용되는 값 = 지역 우선, 없으면 전역)   (SQL Server: dbo.uspConfigGetList)
--   p_recursive = true 면 모든 하위 경로, false 면 바로 아래 자식만. 경로가 값 노드면 그 한 행.
--   p_include_objects = false 면 json(객체) 노드는 빼고 값 노드만 보여준다.
--   비밀(secret) 값은 p_reveal_secrets = true 가 아니면 value 가 NULL (type_desc 는 'secret').
--   등록되지 않은 호스트는 전역 설정을 받는다. 경로가 없으면 오류 없이 0행 (NOTICE).
--   오류: CF002 잘못된 인자
DROP FUNCTION IF EXISTS usp_config_get_list(integer, text, text, text, boolean, boolean);   -- p_reveal_secrets 이전 시그니처
CREATE OR REPLACE FUNCTION usp_config_get_list(
  p_server_type      integer,
  p_config_path      text    DEFAULT '/',
  p_host_name        text    DEFAULT NULL,   -- NULL / '*' = 전역
  p_channel          text    DEFAULT NULL,   -- NULL = 모든 채널
  p_recursive        boolean DEFAULT true,
  p_include_objects  boolean DEFAULT false,
  p_reveal_secrets   boolean DEFAULT false   -- true = 비밀 값도 그대로 (서버 내부 · 워커 전용, API 는 넘기지 않는다)
)
RETURNS TABLE (
  channel text, full_key text, key text, type_desc text, value text,
  source text, updated timestamptz, updated_by text
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_id      integer;
  v_prefix  text;
BEGIN
  p_config_path := coalesce(p_config_path, '/');

  IF p_server_type IS NULL OR left(p_config_path, 1) <> '/' THEN
    RAISE EXCEPTION 'p_server_type 과 p_config_path(''/'' 로 시작) 가 필요합니다.' USING ERRCODE = 'CF002';
  END IF;

  SELECT s.config_server_id INTO v_id FROM ufn_config_server(p_host_name, p_server_type) AS s;
  v_id := coalesce(v_id, 0);
  v_prefix := CASE WHEN p_config_path = '/' THEN '/' ELSE p_config_path || '/' END;

  INSERT INTO log_config_request (config_server_id, server_type, channel, config_path, procedure_name)
  VALUES (v_id, p_server_type, p_channel, p_config_path, 'usp_config_get_list');

  IF NOT EXISTS (SELECT 1 FROM ufn_config_effective(v_id, p_server_type, p_channel) AS e WHERE e.full_key = p_config_path) THEN
    RAISE NOTICE '설정 경로가 없습니다: %', p_config_path;
    RETURN;
  END IF;

  RETURN QUERY
  SELECT e.channel::text, e.full_key::text, e.key::text, e.type_desc::text,
         CASE WHEN e.type = 6 AND NOT coalesce(p_reveal_secrets, false) THEN NULL ELSE e.value END,   -- 비밀 값은 가린다
         e.source, e.updated, e.updated_by::text
  FROM   ufn_config_effective(v_id, p_server_type, p_channel) AS e
  WHERE  (coalesce(p_include_objects, false) OR e.type <> 5)
  AND    (    e.full_key = p_config_path
          OR (p_recursive     AND left(e.full_key, length(v_prefix)) = v_prefix AND e.full_key <> p_config_path)
          OR (NOT p_recursive AND e.parent_key = p_config_path))
  ORDER  BY e.channel, e.full_key COLLATE "C";
END;
$$;

/* TEST CODE
SELECT * FROM usp_config_get_list(1);
SELECT * FROM usp_config_get_list(1, '/db', p_host_name => 'game-01', p_recursive => false, p_include_objects => true);
*/
