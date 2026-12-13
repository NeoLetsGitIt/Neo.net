-- [Config] 경로 하나의 값 조회 (서버에 적용되는 값 = 지역 우선, 없으면 전역)   (SQL Server: dbo.uspConfigGetValue)
--   값 노드면 그 값, json(객체) 노드면 그 아래 전체를 JSON 문자열로 조립해서 돌려준다 ('/' = 문서 전체).
--   등록되지 않은 호스트는 전역 설정을 받는다.
--   경로가 없으면 오류 없이 0행 (SQL Server 의 RETURN 3 + @Value NULL 에 해당, NOTICE 로 알림).
--   비밀(secret) 값은 p_reveal_secrets = true 가 아니면 NULL (객체 JSON 안에서는 null) — value_type 은 'secret'.
--   오류: CF002 잘못된 인자, CF005 채널 모호 (p_channel 지정 필요)
--   객체 조립: 가장 깊은 곳부터 한 단계씩 (재귀 함수 없이). 키·string 은 to_json 으로 이스케이프, number / bool / list 는 원문.
--   jsonb 로 조립하면 키 순서가 바뀌므로 text 로 붙이고, 순서는 ordinal(원본 JSON 순서).
DROP FUNCTION IF EXISTS usp_config_get_value(integer, text, text, text);   -- p_reveal_secrets 이전 시그니처
CREATE OR REPLACE FUNCTION usp_config_get_value(
  p_server_type       integer,
  p_config_path       text,
  p_host_name         text    DEFAULT NULL,    -- NULL / '*' = 전역
  p_channel           text    DEFAULT NULL,    -- NULL = 경로가 있는 채널 (둘 이상이면 오류)
  p_reveal_secrets    boolean DEFAULT false    -- true = 비밀 값도 그대로 (서버 내부 · 워커 전용, API 는 넘기지 않는다)
)
RETURNS TABLE (channel text, value_type text, value text, source text)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_id         integer;
  v_cnt        integer;
  v_chan       text;
  v_type       smallint;
  v_value      text;
  v_type_desc  text;
  v_source     text;
  v_prefix     text;
  v_depth      integer;
  v_min_depth  integer;
BEGIN
  IF p_server_type IS NULL OR p_config_path IS NULL OR left(p_config_path, 1) <> '/' THEN
    RAISE EXCEPTION 'p_server_type 과 p_config_path(''/'' 로 시작) 가 필요합니다.' USING ERRCODE = 'CF002';
  END IF;

  SELECT s.config_server_id INTO v_id FROM ufn_config_server(p_host_name, p_server_type) AS s;
  v_id := coalesce(v_id, 0);   -- 미등록 호스트 → 전역

  SELECT count(*) OVER (), e.channel, e.type, e.value, e.type_desc, e.source
  INTO   v_cnt, v_chan, v_type, v_value, v_type_desc, v_source
  FROM   ufn_config_effective(v_id, p_server_type, p_channel) AS e
  WHERE  e.full_key = p_config_path
  LIMIT  1;

  IF v_cnt > 1 THEN
    RAISE EXCEPTION '여러 채널에 같은 경로가 있습니다. p_channel 을 지정하세요: %', p_config_path USING ERRCODE = 'CF005';
  END IF;

  INSERT INTO log_config_request (config_server_id, server_type, channel, config_path, procedure_name)
  VALUES (v_id, p_server_type, coalesce(v_chan, p_channel), p_config_path, 'usp_config_get_value');

  IF v_cnt IS NULL THEN
    RAISE NOTICE '설정 경로가 없습니다: %', p_config_path;
    RETURN;
  END IF;

  IF v_type = 5 THEN
    v_prefix := CASE WHEN p_config_path = '/' THEN '/' ELSE p_config_path || '/' END;

    IF to_regclass('pg_temp.tmp_config_json') IS NULL THEN
      CREATE TEMP TABLE tmp_config_json (
        full_key    text COLLATE "C" NOT NULL,
        parent_key  text COLLATE "C",
        depth       integer  NOT NULL,
        key         text     NOT NULL,
        type        smallint NOT NULL,
        value       text,
        ordinal     integer  NOT NULL,
        doc         text
      ) ON COMMIT DELETE ROWS;
      CREATE INDEX ON tmp_config_json (parent_key);
    END IF;
    DELETE FROM tmp_config_json;

    INSERT INTO tmp_config_json (full_key, parent_key, depth, key, type, value, ordinal)
    SELECT e.full_key, e.parent_key, e.depth, e.key, e.type, e.value, e.ordinal
    FROM   ufn_config_effective(v_id, p_server_type, v_chan) AS e
    WHERE  e.full_key = p_config_path OR left(e.full_key, length(v_prefix)) = v_prefix;

    SELECT max(t.depth), min(t.depth) INTO v_depth, v_min_depth FROM tmp_config_json AS t;

    WHILE v_depth >= v_min_depth LOOP
      UPDATE tmp_config_json AS p
      SET    doc = '{' || coalesce((
               SELECT string_agg(
                        to_json(c.key)::text || ':' ||
                        CASE c.type
                          WHEN 5 THEN coalesce(c.doc, '{}')
                          WHEN 1 THEN to_json(coalesce(c.value, ''))::text
                          WHEN 0 THEN 'null'
                          WHEN 6 THEN CASE WHEN p_reveal_secrets THEN to_json(coalesce(c.value, ''))::text ELSE 'null' END
                          ELSE coalesce(c.value, 'null')
                        END,
                        ',' ORDER BY c.ordinal, c.full_key)
               FROM   tmp_config_json AS c
               WHERE  c.parent_key = p.full_key), '') || '}'
      WHERE  p.depth = v_depth
      AND    p.type = 5;

      v_depth := v_depth - 1;
    END LOOP;

    SELECT t.doc INTO v_value FROM tmp_config_json AS t WHERE t.full_key = p_config_path;
  ELSIF v_type = 6 AND NOT coalesce(p_reveal_secrets, false) THEN
    v_value := NULL;   -- 비밀 값은 가린다
  END IF;

  RETURN QUERY SELECT v_chan, v_type_desc, v_value, v_source;
END;
$$;

/* TEST CODE
SELECT * FROM usp_config_get_value(1, '/');                               -- 전역 문서 전체
SELECT * FROM usp_config_get_value(1, '/db', p_host_name => 'game-01');   -- 지역 우선
*/
