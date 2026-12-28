-- [System] 오류를 log_error 에 남기고 로그 ID 를 돌려준다   (SQL Server: dbo.uspLogErrorHandle)
--   처리기 안에서 GET DIAGNOSTICS 로 얻은 값을 넘긴다. 다시 던지는 것은 부르는 쪽의 RESIGNAL 이 한다.
--   트랜잭션 안에서 났으면 ROLLBACK 을 먼저 하고 부른다 (뒤에 하면 이 로그도 함께 되돌려진다).
--     DECLARE EXIT HANDLER FOR SQLEXCEPTION
--     BEGIN
--       GET DIAGNOSTICS CONDITION 1 v_no = MYSQL_ERRNO, v_state = RETURNED_SQLSTATE, v_msg = MESSAGE_TEXT;
--       ROLLBACK;
--       CALL usp_log_error_handle(v_no, v_state, v_msg, 'usp_xxx', v_log_id);
--       RESIGNAL SET MESSAGE_TEXT = v_msg;      -- 바깥에서 같은 묶음으로 남기려면 메시지 끝에 ' @RootLogID:n' 을 붙인다 (128자 안에서)
--     END;
DROP PROCEDURE IF EXISTS usp_log_error_handle;

DELIMITER //
CREATE PROCEDURE usp_log_error_handle(
  IN  p_error_number  INT,
  IN  p_sql_state     VARCHAR(5),
  IN  p_message       TEXT,
  IN  p_procedure     VARCHAR(128),
  OUT p_error_log_id  BIGINT
)
BEGIN
  DECLARE v_root  BIGINT DEFAULT NULL;

  SET p_error_log_id = 0;
  IF p_sql_state IS NOT NULL THEN
    IF p_message REGEXP '@RootLogID:[0-9]+' THEN
      SET v_root = CAST(SUBSTRING_INDEX(REGEXP_SUBSTR(p_message, '@RootLogID:[0-9]{1,18}'), ':', -1) AS UNSIGNED);
    END IF;

    INSERT INTO log_error (user_name, error_number, sql_state, error_procedure, error_message, root_error_log_id)
    VALUES (SESSION_USER(), COALESCE(p_error_number, 0), p_sql_state, p_procedure, COALESCE(p_message, ''), v_root);
    SET p_error_log_id = LAST_INSERT_ID();

    IF v_root IS NULL THEN
      UPDATE log_error SET root_error_log_id = p_error_log_id WHERE error_log_id = p_error_log_id;
    END IF;
  END IF;
END//

DELIMITER ;