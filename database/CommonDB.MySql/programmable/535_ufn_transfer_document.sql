-- [Transfer] 저장된 이전 데이터를 문서(JSON) 하나로: { "data_key": [ 행, ... ], ... }. 데이터가 없으면 NULL
DROP FUNCTION IF EXISTS ufn_transfer_document;

DELIMITER //
CREATE FUNCTION ufn_transfer_document(p_transfer_no BIGINT)
RETURNS LONGTEXT
READS SQL DATA
BEGIN
  DECLARE v_seq   INT;
  DECLARE v_doc   LONGTEXT;
  DECLARE v_part  LONGTEXT;

  SELECT MIN(d.seq_no) INTO v_seq FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no;
  WHILE v_seq IS NOT NULL DO
    SELECT CONCAT(JSON_QUOTE(d.data_key), ':', d.json_data) INTO v_part FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no AND d.seq_no = v_seq;
    SET v_doc = CONCAT(COALESCE(CONCAT(v_doc, ','), '{'), v_part);
    SELECT MIN(d.seq_no) INTO v_seq FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no AND d.seq_no > v_seq;
  END WHILE;
  RETURN CONCAT(v_doc, '}');
END//

DELIMITER ;