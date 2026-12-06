-- [Config] JSON 객체를 경로별 노드로 펼친다 (uspConfigImportJson 의 1단계 + @Debug = 1 결과에 해당)
--   SQL Server 는 깊이마다 OPENJSON 을 반복했지만 여기서는 재귀 CTE + json_each 한 문장이다.
--   반드시 json 타입을 쓴다: jsonb 는 키 순서를 바꾸고 중복 키를 합쳐 버려 ordinal(원본 순서)·중복 검사가 불가능하다.
--   배열은 펼치지 않고 list 값으로 원문 그대로 둔다.
--   too_deep = true : p_max_depth 깊이의 객체에 아직 자식이 있다 (호출자가 거부)
--   단독 실행 = 저장 없이 펼친 결과 확인용 (예전 @Debug = 1).
CREATE OR REPLACE FUNCTION ufn_config_flatten_json(
  p_json       json,
  p_max_depth  integer DEFAULT 30
)
RETURNS TABLE (
  full_key text, parent_key text, depth integer, key text, type smallint,
  value text, ordinal integer, too_deep boolean
)
LANGUAGE sql
IMMUTABLE
AS $$
  WITH RECURSIVE n AS (
    SELECT '/'::text AS full_key, NULL::text AS parent_key, 0 AS depth, ''::text AS key,
           5::smallint AS type, NULL::text AS value, p_json AS raw, 0::bigint AS ordinal
    WHERE  json_typeof(p_json) = 'object'
    UNION ALL
    SELECT CASE WHEN n.full_key = '/' THEN '' ELSE n.full_key END || '/' || j.key,
           n.full_key,
           n.depth + 1,
           j.key,
           CASE json_typeof(j.value)
             WHEN 'null' THEN 0 WHEN 'string' THEN 1 WHEN 'number' THEN 2
             WHEN 'boolean' THEN 3 WHEN 'array' THEN 4 ELSE 5 END::smallint,
           CASE json_typeof(j.value)
             WHEN 'string' THEN j.value #>> '{}'          -- 따옴표·이스케이프를 푼 문자열
             WHEN 'null'   THEN NULL
             WHEN 'object' THEN NULL
             ELSE j.value::text                           -- number / bool / 배열은 원문 그대로
           END,
           CASE WHEN json_typeof(j.value) = 'object' THEN j.value END,
           j.ord
    FROM   n
    CROSS  JOIN LATERAL json_each(n.raw) WITH ORDINALITY AS j(key, value, ord)
    WHERE  n.type = 5
    AND    n.depth < p_max_depth
  )
  SELECT n.full_key, n.parent_key, n.depth, n.key, n.type, n.value, n.ordinal::integer,
         (n.type = 5 AND n.depth >= p_max_depth AND EXISTS (SELECT 1 FROM json_each(n.raw)))
  FROM   n;
$$;

/* TEST CODE
SELECT * FROM ufn_config_flatten_json('{"db":{"host":"localhost","port":5432,"opts":[1,2]},"debug":false}')
ORDER BY depth, parent_key, ordinal;
*/
