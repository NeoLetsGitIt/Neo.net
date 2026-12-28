-- [Transfer] 이전 데이터 문서 { "data_key": [ 행, ... ], ... } 를 임시 테이블 tmp_transfer_split 로 나눈다 (import · save_data 공통)
--   오류: CF002 JSON 객체가 아님 / 값이 행 배열이 아님 / 키가 300자를 넘음
DROP PROCEDURE IF EXISTS usp_transfer_split_document;

DELIMITER //
CREATE PROCEDURE usp_transfer_split_document(IN p_json LONGTEXT)
BEGIN
  DECLARE v_keys  LONGTEXT;
  DECLARE v_i     INT DEFAULT 0;
  DECLARE v_key   TEXT;
  DECLARE v_part  LONGTEXT;
  DECLARE v_msg   VARCHAR(128);

  IF p_json IS NULL OR NOT JSON_VALID(p_json) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '문서가 JSON 이 아닙니다.', MYSQL_ERRNO = 50002;
  ELSEIF JSON_TYPE(p_json) <> 'OBJECT' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '문서는 { "테이블": [행...] } 형식의 JSON 객체여야 합니다.', MYSQL_ERRNO = 50002;
  END IF;

  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_split;
  CREATE TEMPORARY TABLE tmp_transfer_split (seq_no INT NOT NULL PRIMARY KEY, data_key VARCHAR(300) NOT NULL, row_count INT NOT NULL, json_data LONGTEXT NOT NULL) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;

  SET v_keys = JSON_KEYS(p_json);
  WHILE v_i < JSON_LENGTH(v_keys) DO
    SET v_key = JSON_UNQUOTE(JSON_EXTRACT(v_keys, CONCAT('$[', v_i, ']'))), v_i = v_i + 1;
    SET v_part = JSON_EXTRACT(p_json, CONCAT('$.', JSON_QUOTE(v_key)));
    IF COALESCE(JSON_TYPE(v_part), '') <> 'ARRAY' OR CHAR_LENGTH(v_key) > 300 THEN
      SET v_msg = LEFT(CONCAT('값이 행 배열이 아니거나 키가 300자를 넘습니다: ', v_key), 128);
      SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50002;
    END IF;
    INSERT INTO tmp_transfer_split VALUES (v_i, v_key, JSON_LENGTH(v_part), v_part);
  END WHILE;
END//

DELIMITER ;