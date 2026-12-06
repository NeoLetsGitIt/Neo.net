-- Config 함수 동작 확인 (psql 로 실행:  psql "<연결>" -v ON_ERROR_STOP=1 -f test/config_smoke.sql)
-- 한 트랜잭션에서 실행하고 마지막에 되돌린다 (데이터 남지 않음).
BEGIN;

SELECT * FROM ufn_config_flatten_json('{"db":{"host":"localhost","port":5432,"opts":[1, 2]},"name":"a\"b","debug":false,"x":null}')
ORDER BY depth, parent_key, ordinal;

SELECT * FROM usp_config_import_json(1, '{"db":{"host":"localhost","port":5432,"opts":[1, 2]},"name":"a\"b","debug":false,"x":null}', 'config');
SELECT * FROM usp_config_import_json(1, '{"db":{"port":15432}}', 'config', p_host_name => 'game-01', p_server_no => 101);

-- 지역 우선 / 전역
SELECT * FROM usp_config_get_value(1, '/', p_host_name => 'game-01');   -- {"db":{"host":"localhost","port":15432,"opts":[1, 2]},"name":"a\"b","debug":false,"x":null}
SELECT * FROM usp_config_get_value(1, '/db/port');                      -- 5432 (global)
SELECT * FROM usp_config_get_list(1, '/db', p_host_name => 'game-01');

-- 값 변경
SELECT * FROM usp_config_set_value(1, '/debug', ' TRUE ');              -- true
SELECT * FROM usp_config_set_value(1, '/x', '[3]');                     -- null 노드 → list
SELECT * FROM usp_config_set_value(1, '/db/host', 'db-02', p_host_name => 'game-01');
SELECT * FROM usp_config_delete_local('game-01', 1, '/db/port');

-- 오류 (SQLSTATE 확인)
DO $$
DECLARE v_state text;
BEGIN
  BEGIN PERFORM usp_config_set_value(1, '/db/port', 'abc');            EXCEPTION WHEN OTHERS THEN v_state := SQLSTATE; END;
  ASSERT v_state = 'CF004', 'number 타입 검증 실패: ' || coalesce(v_state, 'none');
  v_state := NULL;
  BEGIN PERFORM usp_config_set_value(1, '/nope', '1');                 EXCEPTION WHEN OTHERS THEN v_state := SQLSTATE; END;
  ASSERT v_state = 'CF003', '경로 없음 검증 실패';
  v_state := NULL;
  BEGIN PERFORM usp_config_import_json(1, '{"a":1,"a":2}');            EXCEPTION WHEN OTHERS THEN v_state := SQLSTATE; END;
  ASSERT v_state = 'CF002', '중복 키 검증 실패';
  v_state := NULL;
  BEGIN PERFORM usp_config_import_json(1, '{"a/b":1}');                EXCEPTION WHEN OTHERS THEN v_state := SQLSTATE; END;
  ASSERT v_state = 'CF002', '''/'' 키 검증 실패';
  v_state := NULL;
  BEGIN PERFORM usp_config_import_json(1, '{"db":1}', 'config', p_host_name => 'game-01'); EXCEPTION WHEN OTHERS THEN v_state := SQLSTATE; END;
  ASSERT v_state = 'CF004', '지역 타입 충돌 검증 실패';
  RAISE NOTICE '오류 검증 통과';
END $$;

SELECT procedure_name, count(*) FROM log_config_request GROUP BY procedure_name ORDER BY 1;

ROLLBACK;
