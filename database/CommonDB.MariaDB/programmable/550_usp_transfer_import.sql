DELIMITER //
-- [Transfer] 이전 데이터 가져오기 (JSON → 이 DB)   (SQL Server: dbo.uspTransferImport)
--   데이터는 p_transfer_no (transfer_data) 또는 p_json 문서({ "data_key": [행...] }) 중 하나로 받는다.
--   테이블(data_key)마다 import 쿼리 하나를 골라 process_idx 순서로 실행한다 (규칙이 여럿이면 MERGE > INSERT-BY-REFERRING > INSERT-BY-KEY/OWNER).
--   p_new_owner_key : 규칙의 owner 컬럼(INSERT-BY-OWNER / MERGE 는 key 컬럼)을 이 값으로 바꿔 넣는다
--   p_debug = TRUE 면 JSON 을 읽어 보기만 하고(행 수 확인) 쓰지 않는다.
--   전체가 한 트랜잭션이다: 바깥 트랜잭션이 없으면 스스로 열고, 있으면 SAVEPOINT 까지만 되돌린다.
--   오류: CF002 잘못된 인자, CF003 쿼리 / 데이터 없음, CF004 규칙에 없는 테이블 (아무것도 하지 않음). 그 밖의 오류는 앞에 [transfer_no/테이블] 을 붙인다.
CREATE OR REPLACE PROCEDURE usp_transfer_import(
  IN p_rule_set       VARCHAR(100),
  IN p_transfer_no    BIGINT,
  IN p_json           LONGTEXT,
  IN p_new_owner_key  BIGINT,
  IN p_options        LONGTEXT,
  IN p_debug          BOOLEAN
)
BEGIN
  DECLARE v_id, v_i, v_n  INT DEFAULT 0;
  DECLARE v_name    VARCHAR(300);
  DECLARE v_key     VARCHAR(400);
  DECLARE v_part, v_query  LONGTEXT;
  DECLARE v_bad     TEXT;
  DECLARE v_msg     VARCHAR(512);
  DECLARE v_rows    BIGINT;
  DECLARE v_tz      VARCHAR(64) DEFAULT @@session.time_zone;
  DECLARE v_own_tx  BOOLEAN DEFAULT @@in_transaction = 0;

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    GET DIAGNOSTICS CONDITION 1 v_msg = MESSAGE_TEXT;
    IF v_own_tx THEN ROLLBACK; ELSE ROLLBACK TO SAVEPOINT sp_transfer; END IF;
    SET SESSION time_zone = v_tz;
    SET @JsonData = NULL;
    SET v_msg = LEFT(CONCAT(COALESCE(CONCAT('[', v_key, '] '), ''), v_msg), 128);
    RESIGNAL SET MESSAGE_TEXT = v_msg;
  END;
  IF NOT v_own_tx THEN SAVEPOINT sp_transfer; END IF;

  IF NOT EXISTS (SELECT 1 FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set) THEN
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = '만들어진 이전 쿼리가 없습니다. usp_transfer_build_meta_data 를 먼저 실행하세요.', MYSQL_ERRNO = 50003;
  ELSEIF (p_transfer_no IS NULL) = (p_json IS NULL) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_transfer_no 와 p_json 중 하나만 지정하세요.', MYSQL_ERRNO = 50002;
  ELSEIF p_options IS NOT NULL AND NOT JSON_VALID(p_options) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_options 가 JSON 이 아닙니다.', MYSQL_ERRNO = 50002;
  END IF;

  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_job, tmp_transfer_result;
  CREATE TEMPORARY TABLE tmp_transfer_job (id INT NOT NULL AUTO_INCREMENT PRIMARY KEY, data_key VARCHAR(300), json_data LONGTEXT, json_rows INT, process_idx INT, done BOOLEAN NOT NULL DEFAULT FALSE) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci;
  CREATE TEMPORARY TABLE tmp_transfer_result (id INT NOT NULL AUTO_INCREMENT PRIMARY KEY, data_key VARCHAR(300), execute_type VARCHAR(30), process_idx INT, json_rows INT, affected_rows BIGINT) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci;

  IF p_json IS NULL THEN
    INSERT INTO tmp_transfer_job (data_key, json_data, json_rows) SELECT d.data_key, d.json_data, d.row_count FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no ORDER BY d.seq_no;
    IF NOT EXISTS (SELECT 1 FROM tmp_transfer_job) THEN
      SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = '저장된 이전 데이터가 없습니다.', MYSQL_ERRNO = 50003;
    END IF;
  ELSE
    CALL usp_transfer_split_document(p_json);
    INSERT INTO tmp_transfer_job (data_key, json_data, json_rows) SELECT s.data_key, s.json_data, s.row_count FROM tmp_transfer_split AS s ORDER BY s.seq_no;
  END IF;

  UPDATE tmp_transfer_job AS j
  SET    j.process_idx = (SELECT t.process_idx FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND t.data_key = j.data_key AND t.query_import IS NOT NULL
                          ORDER BY FIELD(t.execute_type, 'MERGE', 'INSERT-BY-REFERRING') = 0, FIELD(t.execute_type, 'MERGE', 'INSERT-BY-REFERRING'), t.process_idx LIMIT 1);
  SELECT GROUP_CONCAT(j.data_key SEPARATOR ', ') INTO v_bad FROM tmp_transfer_job AS j WHERE j.process_idx IS NULL;
  IF v_bad IS NOT NULL THEN
    SET v_msg = LEFT(CONCAT('규칙에 없거나 옮기지 않는 테이블의 데이터가 있어 가져오지 않았습니다: ', v_bad), 128);
    SIGNAL SQLSTATE 'CF004' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50004;
  END IF;

  SET SESSION time_zone = '+00:00';
  SET @OwnerKey = NULL, @NewOwnerKey = p_new_owner_key, @Options = p_options;
  IF v_own_tx THEN START TRANSACTION; END IF;

  job_loop: LOOP
    SET v_id = NULL;
    SELECT j.id INTO v_id FROM tmp_transfer_job AS j WHERE NOT j.done ORDER BY j.process_idx, j.id LIMIT 1;
    IF v_id IS NULL THEN
      LEAVE job_loop;
    END IF;
    SELECT CONCAT_WS('/', p_transfer_no, j.data_key), IF(p_debug, t.query_import_check, t.query_import), j.json_data INTO v_key, v_query, @JsonData
    FROM   tmp_transfer_job AS j JOIN transfer_meta_data AS t ON t.rule_set = p_rule_set AND t.process_idx = j.process_idx WHERE j.id = v_id;
    SET @RowCount = NULL;
    CALL usp_transfer_run_query(v_query, v_rows);
    INSERT INTO tmp_transfer_result (data_key, execute_type, process_idx, json_rows, affected_rows)
    SELECT j.data_key, t.execute_type, j.process_idx, j.json_rows, IF(p_debug, @RowCount, v_rows) FROM tmp_transfer_job AS j JOIN transfer_meta_data AS t ON t.rule_set = p_rule_set AND t.process_idx = j.process_idx WHERE j.id = v_id;
    UPDATE tmp_transfer_job SET done = TRUE WHERE id = v_id;
  END LOOP;
  IF v_own_tx THEN COMMIT; END IF;

  SET SESSION time_zone = v_tz;
  SET @JsonData = NULL, @RowCount = NULL;
  SELECT p_transfer_no AS transfer_no, IF(p_debug, 'CHECK', 'IMPORT') AS mode, r.data_key, r.execute_type, r.process_idx, r.json_rows, r.affected_rows FROM tmp_transfer_result AS r ORDER BY r.id;
END//
DELIMITER ;
