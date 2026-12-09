-- [Config] JSON 설정 문서 등록 (같은 서버/종류/채널의 기존 노드는 통째로 교체)   (SQL Server: dbo.uspConfigImportJson)
--   p_host_name NULL / '*' → 전역(0) 문서.  그 외 → 그 서버의 지역 문서 (미등록 호스트면 자동 등록).
--   거부하는 입력 (CF002):
--     JSON 객체가 아님 / 빈 키 / '/' 가 들어간 키 / 키 200자·경로 700자 초과 / 깊이 30 초과 / 같은 객체 안의 중복 키
--   지역 문서가 전역과 같은 경로에서 객체↔값으로 타입이 다르면 거부한다 (CF004).
--   지금 비밀(secret)인 경로(이 서버 또는 전역)의 값은 다시 등록해도 비밀로 남는다. 비밀이 든 문서는 로그에 원문을 남기지 않는다.
--   전역 문서를 바꾸면 새 전역에 없는 경로(또는 객체↔값 타입이 달라진 경로)의 지역 값은 지운다 (p_keep_orphan_local = true 면 유지).
--   @Debug = 1 은 없앴다 → SELECT * FROM ufn_config_flatten_json(json) 로 확인.
--   트랜잭션: 함수 하나가 호출한 문장(또는 호출자 트랜잭션) 안에서 원자적으로 실행된다. 오류면 전부 되돌린다.
CREATE OR REPLACE FUNCTION usp_config_import_json(
  p_server_type        integer,
  p_json               json,
  p_channel            text    DEFAULT '',
  p_host_name          text    DEFAULT NULL,
  p_server_no          integer DEFAULT NULL,
  p_keep_orphan_local  boolean DEFAULT false
)
RETURNS TABLE (
  config_server_id integer, server_type integer, channel text,
  deleted_nodes integer, inserted_nodes integer, orphan_local_deleted integer
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  c_max_depth  CONSTANT integer := 30;
  v_is_global  boolean := coalesce(btrim(p_host_name), '') IN ('', '*');
  v_id         integer;
  v_bad        text;
  v_deleted    integer := 0;
  v_inserted   integer := 0;
  v_orphans    integer := 0;
BEGIN
  p_channel := coalesce(p_channel, '');

  IF p_server_type IS NULL OR p_server_type NOT BETWEEN 0 AND 255
     OR p_json IS NULL OR json_typeof(p_json) <> 'object' THEN
    RAISE EXCEPTION 'p_server_type(0~255) 과 JSON 객체({ ... }) 형식의 p_json 이 필요합니다.'
      USING ERRCODE = 'CF002';
  END IF;

  -- 1) 펼치기 (세션 임시 테이블은 한 번만 만들고 재사용, 커밋 때 비워진다)
  IF to_regclass('pg_temp.tmp_config_node') IS NULL THEN
    CREATE TEMP TABLE tmp_config_node (
      full_key    text COLLATE "C" NOT NULL,
      parent_key  text COLLATE "C",
      depth       integer  NOT NULL,
      key         text COLLATE "C" NOT NULL,
      type        smallint NOT NULL,
      value       text,
      ordinal     integer  NOT NULL,
      too_deep    boolean  NOT NULL
    ) ON COMMIT DELETE ROWS;
  END IF;
  DELETE FROM tmp_config_node;   -- 같은 트랜잭션에서 다시 부른 경우

  INSERT INTO tmp_config_node (full_key, parent_key, depth, key, type, value, ordinal, too_deep)
  SELECT f.full_key, f.parent_key, f.depth, f.key, f.type, f.value, f.ordinal, f.too_deep
  FROM   ufn_config_flatten_json(p_json, c_max_depth) AS f;

  -- 2) 검증
  SELECT n.full_key INTO v_bad
  FROM   tmp_config_node AS n
  WHERE  n.depth > 0
  AND    (n.key = '' OR strpos(n.key, '/') > 0 OR length(n.key) > 200 OR length(n.full_key) > 700)
  ORDER  BY n.depth, n.full_key
  LIMIT  1;
  IF v_bad IS NOT NULL THEN
    RAISE EXCEPTION '사용할 수 없는 키입니다 (빈 키, ''/'' 포함, 키 200자 / 경로 700자 초과): %', v_bad
      USING ERRCODE = 'CF002';
  END IF;

  IF EXISTS (SELECT 1 FROM tmp_config_node AS n WHERE n.too_deep) THEN
    RAISE EXCEPTION 'JSON 깊이가 % 을 넘습니다.', c_max_depth USING ERRCODE = 'CF002';
  END IF;

  SELECT n.full_key INTO v_bad
  FROM   tmp_config_node AS n
  GROUP  BY n.full_key
  HAVING count(*) > 1
  ORDER  BY n.full_key
  LIMIT  1;
  IF v_bad IS NOT NULL THEN
    RAISE EXCEPTION '같은 객체 안에 중복된 키가 있습니다: %', v_bad USING ERRCODE = 'CF002';
  END IF;

  -- 3) 대상 서버
  IF v_is_global THEN
    v_id := 0;
  ELSE
    SELECT s.config_server_id INTO v_id FROM ufn_config_server(p_host_name, p_server_type) AS s;

    -- 지역 문서: 전역과 객체↔값 타입이 다르면 거부
    SELECT n.full_key INTO v_bad
    FROM   tmp_config_node AS n
    JOIN   config_key_value AS g
           ON  g.config_server_id = 0 AND g.server_type = p_server_type AND g.channel = p_channel
           AND g.full_key = n.full_key
    WHERE  (n.type = 5) <> (g.type = 5)
    ORDER  BY n.depth, n.full_key
    LIMIT  1;
    IF v_bad IS NOT NULL THEN
      RAISE EXCEPTION '전역 설정과 객체/값 타입이 다른 경로가 있습니다: %', v_bad USING ERRCODE = 'CF004';
    END IF;

    IF v_id IS NULL THEN
      v_id := usp_config_register_server(p_host_name, p_server_type, p_server_no);
    END IF;
  END IF;

  -- 비밀 표시 유지: 지금 이 서버(또는 전역)에서 비밀인 경로의 값 노드는 다시 등록해도 비밀 (JSON 에는 표시할 방법이 없다)
  UPDATE tmp_config_node AS n
  SET    type = 6
  WHERE  n.type IN (1, 2, 3, 4)
  AND    EXISTS (SELECT 1 FROM config_key_value AS k
                 WHERE k.config_server_id IN (0, coalesce(v_id, 0)) AND k.server_type = p_server_type AND k.channel = p_channel
                 AND k.full_key = n.full_key AND k.type = 6);

  -- 4) 교체
  DELETE FROM config_key_value AS k
  WHERE  k.config_server_id = v_id AND k.server_type = p_server_type AND k.channel = p_channel;
  GET DIAGNOSTICS v_deleted = ROW_COUNT;

  INSERT INTO config_key_value (config_server_id, server_type, channel, full_key, parent_key, depth, key, type, value, ordinal)
  SELECT v_id, p_server_type, p_channel, n.full_key, n.parent_key, n.depth, n.key, n.type, n.value, n.ordinal
  FROM   tmp_config_node AS n;
  GET DIAGNOSTICS v_inserted = ROW_COUNT;

  IF v_is_global AND NOT coalesce(p_keep_orphan_local, false) THEN
    DELETE FROM config_key_value AS l
    WHERE  l.config_server_id <> 0
    AND    l.server_type = p_server_type
    AND    l.channel = p_channel
    AND    NOT EXISTS (SELECT 1 FROM tmp_config_node AS n
                       WHERE n.full_key = l.full_key AND (n.type = 5) = (l.type = 5));
    GET DIAGNOSTICS v_orphans = ROW_COUNT;
  END IF;

  INSERT INTO log_config_request (config_server_id, server_type, channel, config_path, procedure_name, value)
  VALUES (v_id, p_server_type, p_channel, '/', 'usp_config_import_json',
          CASE WHEN EXISTS (SELECT 1 FROM tmp_config_node AS n WHERE n.type = 6) THEN NULL ELSE p_json::text END);   -- 비밀이 든 문서는 로그에 남기지 않는다

  RETURN QUERY SELECT v_id, p_server_type, p_channel, v_deleted, v_inserted, v_orphans;
END;
$$;

/* TEST CODE
SELECT * FROM usp_config_import_json(1, '{"db":{"host":"localhost","port":5432},"debug":false}', 'config');
SELECT * FROM usp_config_import_json(1, '{"db":{"port":15432}}', 'config', p_host_name => 'game-01');
*/
