-- [Transfer] 키 목록을 임시 테이블 tmp_transfer_key 로 읽고 tmp_transfer_ref_key 를 비운다 (export · clean · build 공통)
--   p_keys : JSON 배열 '[1,2]' 또는 쉼표 목록 '1,2'.   오류: CF002 정수 목록이 아님
DROP PROCEDURE IF EXISTS usp_transfer_load_keys;

DELIMITER //
CREATE PROCEDURE usp_transfer_load_keys(IN p_keys LONGTEXT)
BEGIN
  DECLARE v_keys  LONGTEXT DEFAULT TRIM(COALESCE(p_keys, ''));
  DECLARE v_msg   VARCHAR(128);

  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_key, tmp_transfer_ref_key, tmp_transfer_ref_new;
  CREATE TEMPORARY TABLE tmp_transfer_key (key_value BIGINT NOT NULL PRIMARY KEY) ENGINE = InnoDB;
  CREATE TEMPORARY TABLE tmp_transfer_ref_key (table_name VARCHAR(64) NOT NULL, key_value BIGINT NOT NULL, PRIMARY KEY (table_name, key_value)) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;
  CREATE TEMPORARY TABLE tmp_transfer_ref_new (key_value BIGINT NOT NULL PRIMARY KEY) ENGINE = InnoDB;

  IF v_keys <> '' THEN
    IF LEFT(v_keys, 1) <> '[' THEN
      SET v_keys = CONCAT('[', TRIM(TRAILING ',' FROM v_keys), ']');
    END IF;
    IF NOT JSON_VALID(v_keys) OR NOT REPLACE(v_keys, '"', '') REGEXP '^\\[[[:space:]]*-?[0-9]{1,19}([[:space:]]*,[[:space:]]*-?[0-9]{1,19})*[[:space:]]*\\]$' THEN
      SET v_msg = LEFT(CONCAT('p_keys 는 정수 목록이어야 합니다 (JSON 배열 또는 쉼표 목록): ', p_keys), 128);
      SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50002;
    END IF;
    INSERT IGNORE INTO tmp_transfer_key SELECT j.v FROM JSON_TABLE(v_keys, '$[*]' COLUMNS (v BIGINT PATH '$' ERROR ON ERROR)) AS j;
  END IF;
END//

DELIMITER ;