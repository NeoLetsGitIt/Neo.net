-- [Transfer] 규칙의 목록 속성('col:식;col:식')을 행으로   (SQL Server: dbo.ufnTransferSplitList)
--   표를 돌려주는 함수가 없어서 임시 테이블 tmp_transfer_list 에 덧붙인다 (만드는 것은 usp_transfer_load_rule).
--   첫 ':' 앞이 컬럼, 뒤가 식. 식 안에 ';' 는 쓸 수 없다. is_valid = 0 : ':' 이 없거나 컬럼 · 식이 비어 있음.
DROP PROCEDURE IF EXISTS usp_transfer_split_list;

DELIMITER //
CREATE PROCEDURE usp_transfer_split_list(IN p_list TEXT, IN p_rule_id INT, IN p_src VARCHAR(10))
BEGIN
  DECLARE v_rest  TEXT DEFAULT CONCAT(COALESCE(p_list, ''), ';');
  DECLARE v_item  TEXT;
  DECLARE v_col   TEXT;
  DECLARE v_expr  TEXT;
  DECLARE v_no    INT DEFAULT 0;

  WHILE LOCATE(';', v_rest) > 0 DO
    SET v_item = TRIM(SUBSTRING_INDEX(v_rest, ';', 1)), v_rest = SUBSTRING(v_rest, LOCATE(';', v_rest) + 1), v_no = v_no + 1;
    IF v_item <> '' THEN
      SET v_col = TRIM(SUBSTRING_INDEX(v_item, ':', 1)), v_expr = IF(LOCATE(':', v_item) > 0, TRIM(SUBSTRING(v_item, LOCATE(':', v_item) + 1)), '');
      INSERT INTO tmp_transfer_list (rule_id, src, ordinal, item, column_name, expression, is_valid) VALUES (p_rule_id, p_src, v_no, v_item, LEFT(v_col, 200), v_expr, v_col <> '' AND v_expr <> '');
    END IF;
  END WHILE;
END//

DELIMITER ;