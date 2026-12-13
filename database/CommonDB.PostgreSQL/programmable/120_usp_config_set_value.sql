-- [Config] 경로 하나의 값 변경   (SQL Server: dbo.uspConfigSetValue)
--   p_host_name NULL / '*' → 전역 값 변경.  p_reset_local = true(기본)이면 그 경로의 서버별 지역 값도 지워 모든 서버에 같은 값이 적용된다.
--   p_host_name 지정       → 그 서버의 지역 값으로 저장 (전역 노드를 복사해서 덮어씀. 미등록 호스트면 자동 등록).
--   값은 노드 타입에 맞아야 한다:  number = JSON 숫자,  bool = true/false,  list = JSON 배열,  string = 아무 문자열
--   null 노드는 값 모양으로 타입을 정한다 (JSON 리터럴이면 그 타입, 아니면 string).
--   json(객체) 노드는 바꿀 수 없다 → usp_config_import_json 으로 문서를 다시 등록.
--   오류: CF002 잘못된 인자, CF003 경로 없음, CF004 타입 불일치, CF005 채널 모호 (p_channel 지정 필요)
--   비밀(secret, 6) 노드: 값은 아무 문자열. p_secret = true 면 비밀로 표시, false 면 해제(값 모양으로 타입), NULL 이면 지금 상태 유지.
--     전역에서 표시 · 해제하면 남아 있는 지역 값(p_reset_local = false)도 같이 표시 · 해제한다 (해제하면 string).
--     비밀 값은 로그(log_config_request.value)와 결과(old_value / new_value)에 남기지 않는다 (NULL).
--   pg_input_is_valid 를 쓰므로 PostgreSQL 16 이상.
DROP FUNCTION IF EXISTS usp_config_set_value(integer, text, text, text, text, boolean);   -- p_secret 이전 시그니처
CREATE OR REPLACE FUNCTION usp_config_set_value(
  p_server_type  integer,
  p_config_path  text,
  p_value        text,
  p_host_name    text    DEFAULT NULL,
  p_channel      text    DEFAULT NULL,
  p_reset_local  boolean DEFAULT true,
  p_secret       boolean DEFAULT NULL   -- true = 비밀로 표시, false = 해제, NULL = 지금 상태 유지
)
RETURNS TABLE (
  config_server_id integer, server_type integer, channel text, full_key text,
  old_source text, old_value text, new_value text, type_desc text, local_reset integer
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_is_global  boolean := coalesce(btrim(p_host_name), '') IN ('', '*');
  v_id         integer;
  v_cnt        integer;
  v_chan       text;
  v_type       smallint;
  v_new_type   smallint;
  v_old        text;
  v_source     text;
  v_json_type  smallint;
  v_val        text;
  v_reset      integer := 0;
BEGIN
  IF p_server_type IS NULL OR p_config_path IS NULL OR left(p_config_path, 1) <> '/' OR p_value IS NULL THEN
    RAISE EXCEPTION 'p_server_type, p_config_path(''/'' 로 시작), p_value 가 필요합니다.' USING ERRCODE = 'CF002';
  END IF;

  -- 대상 서버 (지역인데 미등록이면 전역 노드만 보고 판단)
  IF v_is_global THEN
    v_id := 0;
  ELSE
    SELECT s.config_server_id INTO v_id FROM ufn_config_server(p_host_name, p_server_type) AS s;
  END IF;

  -- 대상 노드
  SELECT count(*) OVER (), e.channel, e.type, e.value, e.source
  INTO   v_cnt, v_chan, v_type, v_old, v_source
  FROM   ufn_config_effective(coalesce(v_id, 0), p_server_type, p_channel) AS e
  WHERE  e.full_key = p_config_path
  LIMIT  1;

  IF v_cnt IS NULL THEN
    RAISE EXCEPTION '설정 경로가 없습니다: %', p_config_path USING ERRCODE = 'CF003';
  END IF;
  IF v_cnt > 1 THEN
    RAISE EXCEPTION '여러 채널에 같은 경로가 있습니다. p_channel 을 지정하세요: %', p_config_path USING ERRCODE = 'CF005';
  END IF;

  -- 값 검증 / 정규화 (SQL Server 의 OPENJSON('[' + v + ']') 대신 pg_input_is_valid + json_typeof)
  IF pg_input_is_valid(p_value, 'json') THEN
    v_json_type := CASE json_typeof(p_value::json)
                     WHEN 'null' THEN 0 WHEN 'string' THEN 1 WHEN 'number' THEN 2
                     WHEN 'boolean' THEN 3 WHEN 'array' THEN 4 ELSE 5 END;
  END IF;

  v_new_type := v_type;
  IF v_type = 5 THEN
    RAISE EXCEPTION 'json(객체) 노드는 값을 바꿀 수 없습니다. usp_config_import_json 으로 문서를 다시 등록하세요: %', p_config_path
      USING ERRCODE = 'CF004';
  ELSIF p_secret OR (p_secret IS NULL AND v_type = 6) THEN
    v_new_type := 6;
  ELSIF v_type IN (0, 6) THEN
    v_new_type := coalesce(nullif(v_json_type, 5), 1);
  ELSIF (v_type = 2 AND v_json_type IS DISTINCT FROM 2)
     OR (v_type = 3 AND lower(btrim(p_value)) NOT IN ('true', 'false'))
     OR (v_type = 4 AND v_json_type IS DISTINCT FROM 4) THEN
    RAISE EXCEPTION '값이 노드 타입(%)에 맞지 않습니다: % = %',
      CASE v_type WHEN 2 THEN 'number' WHEN 3 THEN 'bool' ELSE 'list' END, p_config_path, p_value
      USING ERRCODE = 'CF004';
  END IF;

  v_val := CASE WHEN v_new_type = 0 THEN NULL
                WHEN v_new_type = 3 THEN lower(btrim(p_value))
                WHEN v_new_type IN (2, 4) THEN btrim(p_value)
                ELSE p_value END;

  IF v_is_global THEN
    UPDATE config_key_value AS k
    SET    value = v_val, type = v_new_type, updated = now(), updated_by = session_user
    WHERE  k.config_server_id = 0 AND k.server_type = p_server_type AND k.channel = v_chan AND k.full_key = p_config_path;

    IF p_reset_local THEN
      DELETE FROM config_key_value AS k
      WHERE  k.config_server_id <> 0 AND k.server_type = p_server_type AND k.channel = v_chan AND k.full_key = p_config_path;
      GET DIAGNOSTICS v_reset = ROW_COUNT;
    ELSIF (v_new_type = 6) <> (v_type = 6) THEN
      -- 남아 있는 지역 값도 비밀 표시를 따른다 (가려지지 않은 사본이 남지 않게)
      UPDATE config_key_value AS k
      SET    type = CASE WHEN v_new_type = 6 THEN 6 ELSE 1 END, updated = now(), updated_by = session_user
      WHERE  k.config_server_id <> 0 AND k.server_type = p_server_type AND k.channel = v_chan AND k.full_key = p_config_path
      AND    k.type IN (1, 2, 3, 4, 6);
    END IF;
  ELSE
    IF v_id IS NULL THEN
      v_id := usp_config_register_server(p_host_name, p_server_type);
    END IF;

    UPDATE config_key_value AS k
    SET    value = v_val, type = v_new_type, updated = now(), updated_by = session_user
    WHERE  k.config_server_id = v_id AND k.server_type = p_server_type AND k.channel = v_chan AND k.full_key = p_config_path;

    IF NOT FOUND THEN
      INSERT INTO config_key_value (config_server_id, server_type, channel, full_key, parent_key, depth, key, type, value, ordinal)
      SELECT v_id, g.server_type, g.channel, g.full_key, g.parent_key, g.depth, g.key, v_new_type, v_val, g.ordinal
      FROM   config_key_value AS g
      WHERE  g.config_server_id = 0 AND g.server_type = p_server_type AND g.channel = v_chan AND g.full_key = p_config_path;
    END IF;
  END IF;

  INSERT INTO log_config_request (config_server_id, server_type, channel, config_path, procedure_name, value)
  VALUES (v_id, p_server_type, v_chan, p_config_path, 'usp_config_set_value',
          CASE WHEN 6 IN (v_type, v_new_type) THEN NULL ELSE p_value END);   -- 비밀 값은 로그에 남기지 않는다

  RETURN QUERY
  SELECT v_id, p_server_type, v_chan, p_config_path, v_source,
         CASE WHEN v_type = 6 THEN NULL ELSE v_old END,
         CASE WHEN v_new_type = 6 THEN NULL ELSE v_val END,
         CASE v_new_type WHEN 0 THEN 'null' WHEN 1 THEN 'string' WHEN 2 THEN 'number'
                         WHEN 3 THEN 'bool' WHEN 4 THEN 'list' WHEN 6 THEN 'secret' END,
         v_reset;
END;
$$;

/* TEST CODE
SELECT * FROM usp_config_set_value(1, '/db/port', '6432');                              -- 전역 (지역 값 초기화)
SELECT * FROM usp_config_set_value(1, '/db/port', '7432', p_host_name => 'game-01');    -- 지역
SELECT * FROM usp_config_set_value(1, '/db/port', 'abc');                               -- CF004
*/
