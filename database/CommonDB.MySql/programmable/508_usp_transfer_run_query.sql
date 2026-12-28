-- [Transfer] transfer_meta_data 의 쿼리 하나를 실행 (';;' 줄로 나뉜 문장을 차례로). p_rows = 바뀐 행 수의 합
--   쿼리가 쓰는 사용자 변수(@OwnerKey, @NewOwnerKey, @Options, @JsonData)는 부르는 쪽이 채운다. 결과는 @JsonOut / @RowCount 로 받는다.
DROP PROCEDURE IF EXISTS usp_transfer_run_query;

DELIMITER //
CREATE PROCEDURE usp_transfer_run_query(IN p_query LONGTEXT, OUT p_rows BIGINT)
BEGIN
  DECLARE v_rest  LONGTEXT DEFAULT p_query;
  DECLARE v_pos   INT;
  DECLARE v_n     BIGINT;

  SET p_rows = 0;
  WHILE v_rest <> '' DO
    SET v_pos = LOCATE('\n;;\n', v_rest);
    SET @neo_transfer_sql = IF(v_pos > 0, LEFT(v_rest, v_pos - 1), v_rest), v_rest = IF(v_pos > 0, SUBSTRING(v_rest, v_pos + 4), '');
    PREPARE neo_transfer_stmt FROM @neo_transfer_sql;
    EXECUTE neo_transfer_stmt;
    SET v_n = ROW_COUNT();
    DEALLOCATE PREPARE neo_transfer_stmt;
    SET p_rows = p_rows + GREATEST(v_n, 0);
  END WHILE;
  SET @neo_transfer_sql = NULL;
END//

DELIMITER ;