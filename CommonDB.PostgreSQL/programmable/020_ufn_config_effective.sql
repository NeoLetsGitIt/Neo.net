-- [Config] 서버에 실제로 적용되는 설정 노드 (전역 + 지역, 같은 경로는 지역 우선)   (SQL Server: dbo.ufnConfigEffective)
--   p_config_server_id 0 이면 전역만. p_channel NULL 이면 모든 채널.
--   source : 'global' / 'local'
--   ROW_NUMBER() ... WHERE rn = 1 대신 PostgreSQL 의 DISTINCT ON 을 쓴다 (지역 id > 0 이라 DESC 로 지역이 먼저).
CREATE OR REPLACE FUNCTION ufn_config_effective(
  p_config_server_id  integer,
  p_server_type       integer,
  p_channel           text DEFAULT NULL
)
RETURNS TABLE (
  node_id integer, config_server_id integer, server_type smallint, channel varchar, full_key varchar,
  parent_key varchar, depth smallint, key varchar, type smallint, type_desc varchar, value text,
  ordinal integer, updated timestamptz, updated_by varchar, source text
)
LANGUAGE sql
STABLE
AS $$
  SELECT DISTINCT ON (k.channel, k.full_key)
         k.node_id, k.config_server_id, k.server_type, k.channel, k.full_key,
         k.parent_key, k.depth, k.key, k.type, k.type_desc, k.value,
         k.ordinal, k.updated, k.updated_by,
         CASE WHEN k.config_server_id = 0 THEN 'global' ELSE 'local' END
  FROM   config_key_value AS k
  WHERE  k.config_server_id IN (0, p_config_server_id)
  AND    k.server_type = p_server_type
  AND    (p_channel IS NULL OR k.channel = p_channel)
  ORDER  BY k.channel, k.full_key, k.config_server_id DESC;
$$;

/* TEST CODE
SELECT * FROM ufn_config_effective(0, 1) ORDER BY channel, full_key;
*/
