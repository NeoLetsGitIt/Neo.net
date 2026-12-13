-- Config 프로시저 동작 확인
--   mariadb --default-character-set=utf8mb4 -u root -p -P 3307 commondb_verify < test/config_smoke.sql
-- 프로시저가 스스로 커밋하므로 롤백 대신 시험용 server_type 250 / 호스트 smoke-01 데이터를 앞뒤로 지운다.
DELETE FROM config_key_value WHERE server_type = 250;
DELETE FROM config_server WHERE host_name = 'smoke-01';
DELETE FROM log_config_request WHERE server_type = 250;

SET @doc = '{"db":{"host":"localhost","port":3306,"opts":[1, 2]},"name":"a\\"b","debug":false,"x":null}';

CALL usp_config_flatten_json(@doc, TRUE);
CALL usp_config_import_json(250, @doc, 'config', NULL, NULL, NULL);
CALL usp_config_import_json(250, '{"db":{"port":13306}}', 'config', 'smoke-01', 101, NULL);

CALL usp_config_get_value(250, '/', 'smoke-01', NULL, NULL);     -- port 13306 (local)
CALL usp_config_get_value(250, '/db/port', NULL, NULL, NULL);    -- 3306 (global)
CALL usp_config_get_list(250, '/db', 'smoke-01', NULL, NULL, NULL, NULL);

CALL usp_config_set_value(250, '/debug', ' TRUE ', NULL, NULL, NULL, NULL);            -- true
CALL usp_config_set_value(250, '/x', '[3]', NULL, NULL, NULL, NULL);                   -- null 노드 → list
CALL usp_config_set_value(250, '/db/host', 'db-02', 'smoke-01', NULL, NULL, NULL);
CALL usp_config_delete_local('smoke-01', 250, '/db/port', NULL);
CALL usp_config_get_value(250, '/', 'smoke-01', NULL, NULL);

-- 오류 (SQLSTATE 확인)
DROP PROCEDURE IF EXISTS tmp_smoke_errors;
DELIMITER //
CREATE PROCEDURE tmp_smoke_errors()
BEGIN
  DECLARE v_state CHAR(5);
  DECLARE v_fail  VARCHAR(1000) DEFAULT '';
  -- 검사는 안쪽 블록에서: 처리기가 아래 SIGNAL 까지 삼키지 않도록 범위를 좁힌다
  BEGIN
  DECLARE CONTINUE HANDLER FOR SQLEXCEPTION GET DIAGNOSTICS CONDITION 1 v_state = RETURNED_SQLSTATE;

  SET v_state = NULL; CALL usp_config_set_value(250, '/db/port', 'abc', NULL, NULL, NULL, NULL);
  IF NOT (v_state <=> 'CF004') THEN SET v_fail = CONCAT(v_fail, ' number:', COALESCE(v_state, '-')); END IF;
  SET v_state = NULL; CALL usp_config_set_value(250, '/nope', '1', NULL, NULL, NULL, NULL);
  IF NOT (v_state <=> 'CF003') THEN SET v_fail = CONCAT(v_fail, ' notfound:', COALESCE(v_state, '-')); END IF;
  SET v_state = NULL; CALL usp_config_import_json(250, '{"a/b":1}', NULL, NULL, NULL, NULL);
  IF NOT (v_state <=> 'CF002') THEN SET v_fail = CONCAT(v_fail, ' slash:', COALESCE(v_state, '-')); END IF;
  SET v_state = NULL; CALL usp_config_import_json(250, '[1]', NULL, NULL, NULL, NULL);
  IF NOT (v_state <=> 'CF002') THEN SET v_fail = CONCAT(v_fail, ' array:', COALESCE(v_state, '-')); END IF;
  SET v_state = NULL; CALL usp_config_import_json(250, '{"a":1,"a":2}', NULL, NULL, NULL, NULL);
  IF NOT (v_state <=> 'CF002') THEN SET v_fail = CONCAT(v_fail, ' dup:', COALESCE(v_state, '-')); END IF;
  SET v_state = NULL; CALL usp_config_import_json(250, '{"db":1}', 'config', 'smoke-01', NULL, NULL);
  IF NOT (v_state <=> 'CF004') THEN SET v_fail = CONCAT(v_fail, ' conflict:', COALESCE(v_state, '-')); END IF;
  SET v_state = NULL; CALL usp_config_delete_local('nobody', 250, NULL, NULL);
  IF NOT (v_state <=> 'CF003') THEN SET v_fail = CONCAT(v_fail, ' host:', COALESCE(v_state, '-')); END IF;

  END;

  IF v_fail = '' THEN
    SELECT '오류 검증 통과' AS result;
  ELSE
    SET v_fail = CONCAT('오류 검증 실패:', v_fail);
    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT = v_fail;   -- 클라이언트 종료 코드 1
  END IF;
END //
DELIMITER ;
CALL tmp_smoke_errors();
DROP PROCEDURE tmp_smoke_errors;

-- 바깥 트랜잭션: 프로시저가 커밋하지 않고 바깥 ROLLBACK 에 따라야 한다
START TRANSACTION;
CALL usp_config_set_value(250, '/db/port', '9999', NULL, NULL, NULL, NULL);
ROLLBACK;
CALL usp_config_get_value(250, '/db/port', NULL, NULL, NULL);    -- 3306 이어야 함 (9999 아님)

SELECT procedure_name, COUNT(*) FROM log_config_request WHERE server_type = 250 GROUP BY procedure_name ORDER BY 1;

DELETE FROM config_key_value WHERE server_type = 250;
DELETE FROM config_server WHERE host_name = 'smoke-01';
DELETE FROM log_config_request WHERE server_type = 250;
