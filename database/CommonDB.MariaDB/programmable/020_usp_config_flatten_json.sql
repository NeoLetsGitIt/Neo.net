DELIMITER //
-- [Config] JSON 객체를 경로별 노드로 펼쳐 임시 테이블 tmp_config_node 에 채운다
--   (uspConfigImportJson 의 1단계. p_select = TRUE 면 결과도 돌려준다 = 예전 @Debug = 1)
--   재귀 CTE + JSON_KEYS / JSON_TABLE. 깊이는 30 까지 펼치고, 더 깊으면 too_deep = TRUE.
--   MariaDB 의 JSON 은 텍스트 그대로라 원본 키 순서(ordinal)가 유지되고 중복 키는 JSON_KEYS 가 하나로 합치지만
--   JSON_LENGTH 는 원본 멤버 수를 세므로 둘을 비교해 dup_keys 로 표시한다 (MySQL 은 이것도 불가능).
CREATE OR REPLACE PROCEDURE usp_config_flatten_json(IN p_json LONGTEXT, IN p_select BOOLEAN)
BEGIN
  DECLARE c_max_depth INT DEFAULT 30;

  CREATE TEMPORARY TABLE IF NOT EXISTS tmp_config_node (
    full_key    VARCHAR(4000) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
    parent_key  VARCHAR(4000) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NULL,
    depth       INT           NOT NULL,
    key_name    VARCHAR(1000) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin NOT NULL,
    `type`      TINYINT       NOT NULL,
    `value`     LONGTEXT      NULL,
    ordinal     INT           NOT NULL,
    too_deep    BOOLEAN       NOT NULL,
    dup_keys    BOOLEAN       NOT NULL      -- 객체 안에 중복 키가 있음 (JSON_KEYS 는 중복을 하나로 합쳐 돌려준다)
  );
  DELETE FROM tmp_config_node;

  INSERT INTO tmp_config_node (full_key, parent_key, depth, key_name, `type`, `value`, ordinal, too_deep, dup_keys)
  WITH RECURSIVE n (full_key, parent_key, depth, key_name, v, ordinal) AS (
    SELECT CAST('/' AS CHAR(4000)), CAST(NULL AS CHAR(4000)), 0, CAST('' AS CHAR(1000)), p_json, 0
    UNION ALL
    SELECT CONCAT(IF(n.full_key = '/', '', n.full_key), '/', k.key_name),
           n.full_key,
           n.depth + 1,
           k.key_name,
           JSON_EXTRACT(n.v, CONCAT('$.', JSON_QUOTE(k.key_name))),
           k.ord
    FROM   n
    JOIN   JSON_TABLE(JSON_KEYS(n.v), '$[*]' COLUMNS (ord FOR ORDINALITY, key_name VARCHAR(1000) PATH '$')) AS k
    WHERE  JSON_TYPE(n.v) = 'OBJECT'
    AND    n.depth < c_max_depth
  )
  SELECT n.full_key, n.parent_key, n.depth, n.key_name,
         CASE JSON_TYPE(n.v) WHEN 'NULL' THEN 0 WHEN 'STRING' THEN 1 WHEN 'BOOLEAN' THEN 3
                             WHEN 'ARRAY' THEN 4 WHEN 'OBJECT' THEN 5 ELSE 2 END,
         CASE JSON_TYPE(n.v) WHEN 'STRING' THEN JSON_UNQUOTE(n.v)
                             WHEN 'NULL'   THEN NULL
                             WHEN 'OBJECT' THEN NULL
                             ELSE n.v END,
         n.ordinal,
         (JSON_TYPE(n.v) = 'OBJECT' AND n.depth >= c_max_depth AND JSON_LENGTH(n.v) > 0),
         (JSON_TYPE(n.v) = 'OBJECT' AND JSON_LENGTH(n.v) <> COALESCE(JSON_LENGTH(JSON_KEYS(n.v)), 0))
  FROM   n;

  IF p_select THEN
    SELECT * FROM tmp_config_node ORDER BY depth, parent_key, ordinal;
  END IF;
END //
DELIMITER ;
