-- [Transfer] 이전 데이터 내보내기 (원본 DB → JSON)   (SQL Server: dbo.uspTransferExport)
--   transfer_meta_data 의 query_export 를 process_idx 순서로 실행한다 (참조되는 테이블의 키를 먼저 모은다).
--   p_keys      : INSERT-BY-KEY / DELETE 규칙의 키 목록. JSON 배열 '[1,2]' 또는 쉼표 목록 '1,2'
--   p_owner_key : INSERT-BY-OWNER / MERGE 규칙의 키
--   p_options   : 규칙 조건에서 @Options 로 쓰는 JSON 객체
--   테이블(data_key)마다 한 행 (행이 없는 테이블은 빠진다). p_save(NULL = TRUE) 면 transfer_data 에 p_transfer_no 로 저장하고 json_data 는 NULL 로 돌려준다.
--   p_debug = TRUE 면 규칙별 결과를 보여주고 저장하지 않는다.
--   여러 테이블을 같은 시점으로 읽으려면 REPEATABLE READ 트랜잭션이 필요하다 → 스스로 연다 (트랜잭션 안에서 부르지 않는다). TIMESTAMP 는 UTC 로 나간다.
--   테이블 하나의 JSON 은 max_allowed_packet 보다 클 수 없다.
--   오류: CF002 잘못된 인자, CF003 쿼리 없음(usp_transfer_build_meta_data 필요), CF004 이미 저장된 transfer_no
DROP PROCEDURE IF EXISTS usp_transfer_export;

DELIMITER //
CREATE PROCEDURE usp_transfer_export(
  IN p_rule_set     VARCHAR(100),
  IN p_owner_key    BIGINT,
  IN p_keys         LONGTEXT,
  IN p_options      LONGTEXT,
  IN p_transfer_no  BIGINT,
  IN p_save         BOOLEAN,
  IN p_overwrite    BOOLEAN,
  IN p_debug        BOOLEAN
)
BEGIN
  DECLARE v_save    BOOLEAN DEFAULT COALESCE(p_save, TRUE) AND NOT COALESCE(p_debug, FALSE);
  DECLARE v_idx     INT;
  DECLARE v_key     VARCHAR(64);
  DECLARE v_type    VARCHAR(30);
  DECLARE v_export, v_reffer  LONGTEXT;
  DECLARE v_rows, v_ref  BIGINT;
  DECLARE v_msg     VARCHAR(512);
  DECLARE v_gcm     BIGINT UNSIGNED DEFAULT @@session.group_concat_max_len;
  DECLARE v_tz      VARCHAR(64) DEFAULT @@session.time_zone;

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    GET DIAGNOSTICS CONDITION 1 v_msg = MESSAGE_TEXT;
    ROLLBACK;
    SET SESSION group_concat_max_len = v_gcm, SESSION time_zone = v_tz;
    SET @JsonOut = NULL;
    SET v_msg = LEFT(CONCAT(COALESCE(CONCAT('[', v_key, '] '), ''), v_msg), 128);
    RESIGNAL SET MESSAGE_TEXT = v_msg;
  END;

  IF NOT EXISTS (SELECT 1 FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set) THEN
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = '만들어진 이전 쿼리가 없습니다. usp_transfer_build_meta_data 를 먼저 실행하세요.', MYSQL_ERRNO = 50003;
  ELSEIF p_owner_key IS NULL AND TRIM(COALESCE(p_keys, '')) = '' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_owner_key 나 p_keys 중 하나는 필요합니다.', MYSQL_ERRNO = 50002;
  ELSEIF v_save AND p_transfer_no IS NULL THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_save = TRUE 면 p_transfer_no 가 필요합니다.', MYSQL_ERRNO = 50002;
  ELSEIF p_options IS NOT NULL AND NOT JSON_VALID(p_options) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_options 가 JSON 이 아닙니다.', MYSQL_ERRNO = 50002;
  ELSEIF v_save AND NOT COALESCE(p_overwrite, FALSE) AND EXISTS (SELECT 1 FROM transfer_data AS d WHERE d.transfer_no = p_transfer_no) THEN
    SIGNAL SQLSTATE 'CF004' SET MESSAGE_TEXT = '이미 저장된 이전 데이터가 있습니다 (p_overwrite = TRUE 로 교체).', MYSQL_ERRNO = 50004;
  END IF;

  CALL usp_transfer_load_keys(p_keys);
  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_out;
  CREATE TEMPORARY TABLE tmp_transfer_out (process_idx INT NOT NULL PRIMARY KEY, data_key VARCHAR(64), execute_type VARCHAR(30), row_count INT, reffer_keys BIGINT, json_data LONGTEXT) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;
  SET SESSION group_concat_max_len = 1073741824, SESSION time_zone = '+00:00';
  SET @OwnerKey = p_owner_key, @NewOwnerKey = NULL, @Options = p_options, @JsonData = NULL;

  START TRANSACTION WITH CONSISTENT SNAPSHOT;
  SELECT MIN(t.process_idx) INTO v_idx FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND (t.query_export IS NOT NULL OR t.query_reffer IS NOT NULL);
  WHILE v_idx IS NOT NULL DO
    SELECT t.data_key, t.execute_type, t.query_export, t.query_reffer INTO v_key, v_type, v_export, v_reffer FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND t.process_idx = v_idx;
    SET @JsonOut = NULL, v_ref = NULL;
    IF v_export IS NOT NULL THEN
      CALL usp_transfer_run_query(v_export, v_rows);
      IF @JsonOut IS NOT NULL AND NOT JSON_VALID(@JsonOut) THEN
        SIGNAL SQLSTATE 'CF005' SET MESSAGE_TEXT = 'JSON 이 잘렸습니다. max_allowed_packet 을 늘리세요.', MYSQL_ERRNO = 50005;
      END IF;
    END IF;
    IF v_reffer IS NOT NULL THEN
      DELETE FROM tmp_transfer_ref_new;
      CALL usp_transfer_run_query(v_reffer, v_ref);
      INSERT IGNORE INTO tmp_transfer_ref_key SELECT v_key, n.key_value FROM tmp_transfer_ref_new AS n;
    END IF;
    INSERT INTO tmp_transfer_out VALUES (v_idx, v_key, v_type, COALESCE(JSON_LENGTH(@JsonOut), 0), v_ref, @JsonOut);
    SELECT MIN(t.process_idx) INTO v_idx FROM transfer_meta_data AS t WHERE t.rule_set = p_rule_set AND (t.query_export IS NOT NULL OR t.query_reffer IS NOT NULL) AND t.process_idx > v_idx;
  END WHILE;
  SET v_key = NULL;

  IF v_save THEN
    DELETE FROM transfer_data WHERE transfer_no = p_transfer_no;
    INSERT INTO transfer_data (transfer_no, seq_no, rule_set, data_key, row_count, json_data, registered_by)
    SELECT p_transfer_no, ROW_NUMBER() OVER (ORDER BY a.seq), p_rule_set, a.data_key, a.row_count, a.json_data, SESSION_USER()
    FROM  (SELECT o.data_key, MIN(o.process_idx) AS seq, SUM(o.row_count) AS row_count, CONCAT('[', GROUP_CONCAT(SUBSTRING(o.json_data, 2, CHAR_LENGTH(o.json_data) - 2) ORDER BY o.process_idx SEPARATOR ','), ']') AS json_data
           FROM   tmp_transfer_out AS o WHERE o.json_data IS NOT NULL GROUP BY o.data_key) AS a;
  END IF;
  COMMIT;

  IF p_debug THEN
    SELECT NULL AS transfer_no, o.* FROM tmp_transfer_out AS o ORDER BY o.process_idx;
  ELSE
    SELECT IF(v_save, p_transfer_no, NULL) AS transfer_no, MIN(o.process_idx) AS process_idx, o.data_key, MIN(o.execute_type) AS execute_type, SUM(o.row_count) AS row_count, SUM(o.reffer_keys) AS reffer_keys,
           IF(v_save, NULL, CONCAT('[', GROUP_CONCAT(SUBSTRING(o.json_data, 2, CHAR_LENGTH(o.json_data) - 2) ORDER BY o.process_idx SEPARATOR ','), ']')) AS json_data
    FROM   tmp_transfer_out AS o WHERE o.json_data IS NOT NULL GROUP BY o.data_key ORDER BY 2;
  END IF;
  SET SESSION group_concat_max_len = v_gcm, SESSION time_zone = v_tz;
  SET @JsonOut = NULL;
END//

DELIMITER ;