DELIMITER //
-- [Transfer] 이전 데이터 문서(JSON)를 transfer_data 에 저장   (SQL Server: dbo.uspTransferSaveData)
--   문서 형식: { "data_key": [ 행, ... ], ... }  (usp_transfer_get_data 가 만드는 형식). 저장한 뒤 usp_transfer_import(rule_set, p_transfer_no, ...) 로 가져온다.
--   이미 있는 transfer_no 는 p_overwrite = TRUE 일 때만 교체한다.   오류: CF002 잘못된 인자, CF004 이미 저장된 transfer_no
CREATE OR REPLACE PROCEDURE usp_transfer_save_data(
  IN p_transfer_no  BIGINT,
  IN p_json         LONGTEXT,
  IN p_rule_set     VARCHAR(100),     -- 기록용
  IN p_overwrite    BOOLEAN
)
BEGIN
  DECLARE v_deleted  BIGINT;
  DECLARE v_own_tx   BOOLEAN DEFAULT @@in_transaction = 0;

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    IF v_own_tx THEN ROLLBACK; ELSE ROLLBACK TO SAVEPOINT sp_transfer; END IF;
    RESIGNAL;
  END;
  IF NOT v_own_tx THEN SAVEPOINT sp_transfer; END IF;

  IF p_transfer_no IS NULL THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_transfer_no 가 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;
  CALL usp_transfer_split_document(p_json);
  IF NOT COALESCE(p_overwrite, FALSE) AND EXISTS (SELECT 1 FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no) THEN
    SIGNAL SQLSTATE 'CF004' SET MESSAGE_TEXT = '이미 저장된 이전 데이터가 있습니다 (p_overwrite = TRUE 로 교체).', MYSQL_ERRNO = 50004;
  END IF;

  IF v_own_tx THEN START TRANSACTION; END IF;
  DELETE FROM transfer_data WHERE transfer_no = p_transfer_no;
  SET v_deleted = ROW_COUNT();
  INSERT INTO transfer_data (transfer_no, seq_no, rule_set, data_key, row_count, json_data, registered_by)
  SELECT p_transfer_no, s.seq_no, p_rule_set, s.data_key, s.row_count, s.json_data, SESSION_USER() FROM tmp_transfer_split AS s;
  IF v_own_tx THEN COMMIT; END IF;

  SELECT p_transfer_no AS transfer_no, v_deleted AS replaced_rows, COUNT(*) AS tables, COALESCE(SUM(d.row_count), 0) AS total_rows FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no;
END//
DELIMITER ;
