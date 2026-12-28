DELIMITER //
-- [Transfer] 이전 후 원본 정리 (옮긴 데이터 삭제 / MERGE 테이블 초기화)   (SQL Server: dbo.uspTransferClean)
--   참조되는 테이블의 키를 모두 모은 다음 process_idx 의 역순(참조하는 쪽부터)으로 지운다 — 외래 키가 있어도 지워진다.
--     INSERT-BY-* / DELETE : DELETE,  MERGE : init_list 대로 (NULL = 그대로, DELETE, UPDATE)
--   p_keys / p_owner_key / p_options 는 usp_transfer_export 에 준 값과 같아야 한다.
--   전체가 한 트랜잭션이다 (여는 방법은 usp_transfer_import 와 같다). p_debug = TRUE 면 지울(바꿀) 행 수만 보여주고 쓰지 않는다.
--   오류: CF002 잘못된 인자, CF003 쿼리 없음
CREATE OR REPLACE PROCEDURE usp_transfer_clean(
  IN p_rule_set   VARCHAR(100),
  IN p_owner_key  BIGINT,
  IN p_keys       LONGTEXT,
  IN p_options    LONGTEXT,
  IN p_debug      BOOLEAN
)
BEGIN
  DECLARE v_idx     INT;
  DECLARE v_key     VARCHAR(64);
  DECLARE v_query   LONGTEXT;
  DECLARE v_rows    BIGINT;
  DECLARE v_msg     VARCHAR(512);
  DECLARE v_tz      VARCHAR(64) DEFAULT @@session.time_zone;
  DECLARE v_own_tx  BOOLEAN DEFAULT @@in_transaction = 0;

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    GET DIAGNOSTICS CONDITION 1 v_msg = MESSAGE_TEXT;
    IF v_own_tx THEN ROLLBACK; ELSE ROLLBACK TO SAVEPOINT sp_transfer; END IF;
    SET SESSION time_zone = v_tz;
    SET v_msg = LEFT(CONCAT(COALESCE(CONCAT('[', v_key, '] '), ''), v_msg), 128);
    RESIGNAL SET MESSAGE_TEXT = v_msg;
  END;
  IF NOT v_own_tx THEN SAVEPOINT sp_transfer; END IF;

  IF NOT EXISTS (SELECT 1 FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set) THEN
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = '만들어진 이전 쿼리가 없습니다. usp_transfer_build_meta_data 를 먼저 실행하세요.', MYSQL_ERRNO = 50003;
  ELSEIF p_owner_key IS NULL AND TRIM(COALESCE(p_keys, '')) = '' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_owner_key 나 p_keys 중 하나는 필요합니다.', MYSQL_ERRNO = 50002;
  ELSEIF p_options IS NOT NULL AND NOT JSON_VALID(p_options) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_options 가 JSON 이 아닙니다.', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_transfer_load_keys(p_keys);
  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_result;
  CREATE TEMPORARY TABLE tmp_transfer_result (process_idx INT NOT NULL PRIMARY KEY, reffer_keys BIGINT, affected_rows BIGINT) ENGINE = InnoDB;
  SET SESSION time_zone = '+00:00';
  SET @OwnerKey = p_owner_key, @NewOwnerKey = NULL, @Options = p_options, @JsonData = NULL;
  IF v_own_tx THEN START TRANSACTION; END IF;

  -- 1) 참조 키 모으기 (앞에서부터)
  SELECT MIN(t.process_idx) INTO v_idx FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set;
  WHILE v_idx IS NOT NULL DO
    SELECT t.data_key, t.query_reffer INTO v_key, v_query FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND t.process_idx = v_idx;
    SET v_rows = NULL;
    IF v_query IS NOT NULL THEN
      DELETE FROM tmp_transfer_ref_new;
      CALL usp_transfer_run_query(v_query, v_rows);
      INSERT IGNORE INTO tmp_transfer_ref_key SELECT v_key, n.key_value FROM tmp_transfer_ref_new AS n;
    END IF;
    INSERT INTO tmp_transfer_result VALUES (v_idx, v_rows, NULL);
    SELECT MIN(t.process_idx) INTO v_idx FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND t.process_idx > v_idx;
  END WHILE;

  -- 2) 정리 (뒤에서부터)
  SELECT MAX(t.process_idx) INTO v_idx FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND t.query_clean IS NOT NULL;
  WHILE v_idx IS NOT NULL DO
    SELECT t.data_key, IF(p_debug, t.query_clean_check, t.query_clean) INTO v_key, v_query FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND t.process_idx = v_idx;
    SET @RowCount = NULL;
    CALL usp_transfer_run_query(v_query, v_rows);
    UPDATE tmp_transfer_result SET affected_rows = IF(p_debug, @RowCount, v_rows) WHERE process_idx = v_idx;
    SELECT MAX(t.process_idx) INTO v_idx FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND t.query_clean IS NOT NULL AND t.process_idx < v_idx;
  END WHILE;
  IF v_own_tx THEN COMMIT; END IF;

  SET SESSION time_zone = v_tz;
  SET @RowCount = NULL;
  SELECT IF(p_debug, 'CHECK', 'CLEAN') AS mode, r.process_idx, t.data_key, t.execute_type, SUBSTRING_INDEX(t.query_clean, ' ', 1) AS `action`, r.reffer_keys, r.affected_rows
  FROM   tmp_transfer_result AS r JOIN transfer_meta_data AS t ON t.rule_set = p_rule_set AND t.process_idx = r.process_idx
  WHERE  t.query_clean IS NOT NULL OR t.query_reffer IS NOT NULL
  ORDER  BY r.process_idx DESC;
END//
DELIMITER ;
