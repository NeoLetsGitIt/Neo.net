-- [Config] 호스트 이름 → 설정용 서버 ID   (SQL Server: dbo.ufnConfigServer)
--   p_host_name 이 NULL / '' / '*' 이면 전역(0)을 돌려준다 (server_type 은 인자 그대로).
--   그 외에는 config_server 에서 찾는다. p_server_type 이 NULL 이면 그 호스트의 모든 종류가 나오므로
--   호출하는 쪽에서 행 수(0 = 미등록, 2 이상 = server_type 을 지정해야 함)를 확인한다.
CREATE OR REPLACE FUNCTION ufn_config_server(
  p_host_name    text,
  p_server_type  integer
)
RETURNS TABLE (config_server_id integer, server_type integer)
LANGUAGE sql
STABLE
AS $$
  SELECT 0, p_server_type
  WHERE  coalesce(btrim(p_host_name), '') IN ('', '*')
  UNION ALL
  SELECT s.config_server_id, s.server_type::integer
  FROM   config_server AS s
  WHERE  coalesce(btrim(p_host_name), '') NOT IN ('', '*')
  AND    s.host_name = p_host_name
  AND    (p_server_type IS NULL OR s.server_type = p_server_type);
$$;

/* TEST CODE
SELECT * FROM ufn_config_server('*', 1);
SELECT * FROM ufn_config_server('game-01', NULL);
*/
