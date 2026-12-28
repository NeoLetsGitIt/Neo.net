DELIMITER //
-- [Transfer] 이전 규칙 등록 (XML)   (SQL Server: dbo.uspTransferImportRule — 요소와 속성이 같다)
--   분류 요소 아래의 <TABLE .../> 를 읽는다. 분류 요소의 위치(중첩)는 상관없다.
--     <RULES>
--       <INSERT-BY-KEY>       <TABLE name="character" key="dbid" replace="nickname:CONCAT('@T', dbid);guild_id:0" /> </INSERT-BY-KEY>
--       <INSERT-BY-OWNER>     <TABLE name="account_item" key="account_id" /> </INSERT-BY-OWNER>
--       <INSERT-BY-REFERRING> <TABLE name="item_option" key="item_id" reffer="item" /> </INSERT-BY-REFERRING>
--       <MERGE>               <TABLE name="wallet" key="account_id" merge="gold:SUM" init="gold:0" /> </MERGE>
--       <DELETE>              <TABLE name="character_cache" key="char_id" /> </DELETE>
--       <EXCLUDE>             <TABLE name="server_info" /> </EXCLUDE>
--     </RULES>
--   예전 이름도 받는다: INSERT-BY-CHARACTER → INSERT-BY-KEY, INSERT-BY-ACCOUNT → INSERT-BY-OWNER, EXCEPTION / NOT-FOR-TRANSFER / TRANSFER-GUILD → EXCLUDE
--   TABLE 속성: name(필수) key and replace merge merge_on init reffer owner description   (schema 속성은 없다: 접속한 DB 만 다룬다)
--   식 안의 @OwnerKey @NewOwnerKey @Options(JSON) 는 실행할 때 채워지는 사용자 변수다. 예: and="JSON_VALUE(@Options, '$.MoveSkin') = '1'"
--   p_replace NULL = TRUE : rule_set 을 통째로 교체. FALSE 면 같은 (table, 분류, key) 만 갱신하고 나머지는 추가.
--   규칙이 바뀌면 usp_transfer_build_meta_data 로 쿼리를 다시 만들어야 한다.   오류: CF002 잘못된 인자 / XML
CREATE OR REPLACE PROCEDURE usp_transfer_import_rule(
  IN p_rule_set  VARCHAR(100),
  IN p_rule_xml  LONGTEXT,
  IN p_replace   BOOLEAN
)
BEGIN
  DECLARE v_rule_set  VARCHAR(100) DEFAULT TRIM(p_rule_set);
  DECLARE v_rest      LONGTEXT;
  DECLARE v_tag       TEXT;
  DECLARE v_name      VARCHAR(200);
  DECLARE v_path      VARCHAR(2000) DEFAULT '';     -- 열려 있는 요소 '/A/B'
  DECLARE v_bad       TEXT;
  DECLARE v_msg       VARCHAR(128);
  DECLARE v_deleted, v_updated, v_inserted  BIGINT DEFAULT 0;
  DECLARE v_own_tx    BOOLEAN DEFAULT @@in_transaction = 0;

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    IF v_own_tx THEN ROLLBACK; ELSE ROLLBACK TO SAVEPOINT sp_transfer; END IF;
    RESIGNAL;
  END;
  IF NOT v_own_tx THEN SAVEPOINT sp_transfer; END IF;

  IF COALESCE(v_rule_set, '') = '' OR p_rule_xml IS NULL THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_rule_set 과 p_rule_xml 이 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;

  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_xml;
  CREATE TEMPORARY TABLE tmp_transfer_xml (
    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY, category VARCHAR(200), execute_type VARCHAR(30), table_name TEXT, key_column TEXT, where_and TEXT, replace_list TEXT, merge_list TEXT, merge_on TEXT, init_list TEXT,
    reffer_to TEXT, owner_column TEXT, description TEXT
  ) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci;

  -- 1) XML → 규칙 행 (태그를 하나씩 읽는다)
  SET v_rest = REGEXP_REPLACE(REGEXP_REPLACE(p_rule_xml, '(?s)<!--.*?-->', ''), '(?s)<\\?.*?\\?>', '');
  tag_loop: LOOP
    SET v_tag = REGEXP_SUBSTR(v_rest, '<[^>"'']*(?:"[^"]*"[^>"'']*|''[^'']*''[^>"'']*)*>');
    IF COALESCE(v_tag, '') = '' THEN
      LEAVE tag_loop;
    END IF;
    SET v_rest = SUBSTRING(v_rest, LOCATE(v_tag, v_rest) + CHAR_LENGTH(v_tag));
    SET v_name = LEFT(REGEXP_SUBSTR(SUBSTRING(v_tag, IF(LEFT(v_tag, 2) = '</', 3, 2)), '^[^[:space:]/>]+'), 200);

    IF LEFT(v_tag, 2) = '</' THEN
      IF SUBSTRING_INDEX(v_path, '/', -1) <> v_name OR v_path = '' THEN
        SET v_msg = LEFT(CONCAT('XML 의 여는 태그와 닫는 태그가 맞지 않습니다: ', v_tag), 128);
        SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50002;
      END IF;
      SET v_path = LEFT(v_path, CHAR_LENGTH(v_path) - CHAR_LENGTH(v_name) - 1);
    ELSE
      IF v_name = 'TABLE' THEN
        INSERT INTO tmp_transfer_xml (category, table_name, key_column, where_and, replace_list, merge_list, merge_on, init_list, reffer_to, owner_column, description)
        VALUES (UPPER(SUBSTRING_INDEX(v_path, '/', -1)), ufn_transfer_xml_attr(v_tag, 'name'), ufn_transfer_xml_attr(v_tag, 'key'), ufn_transfer_xml_attr(v_tag, 'and'), ufn_transfer_xml_attr(v_tag, 'replace'),
                ufn_transfer_xml_attr(v_tag, 'merge'), ufn_transfer_xml_attr(v_tag, 'merge_on'), ufn_transfer_xml_attr(v_tag, 'init'), ufn_transfer_xml_attr(v_tag, 'reffer'),
                ufn_transfer_xml_attr(v_tag, 'owner'), ufn_transfer_xml_attr(v_tag, 'description'));
      END IF;
      IF RIGHT(v_tag, 2) <> '/>' THEN
        SET v_path = CONCAT(v_path, '/', v_name);
      END IF;
    END IF;
  END LOOP;

  -- 2) 검증
  IF v_path <> '' OR LOCATE('<', v_rest) > 0 THEN
    SET v_msg = LEFT(CONCAT('XML 이 끝까지 닫히지 않았습니다: ', IF(v_path <> '', v_path, v_rest)), 128);
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50002;
  END IF;
  IF NOT EXISTS (SELECT 1 FROM tmp_transfer_xml) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '<TABLE> 요소가 없습니다.', MYSQL_ERRNO = 50002;
  END IF;

  UPDATE tmp_transfer_xml
  SET    execute_type = CASE WHEN category IN ('INSERT-BY-KEY', 'INSERT-BY-CHARACTER') THEN 'INSERT-BY-KEY'
                             WHEN category IN ('INSERT-BY-OWNER', 'INSERT-BY-ACCOUNT') THEN 'INSERT-BY-OWNER'
                             WHEN category IN ('INSERT-BY-REFERRING', 'MERGE', 'DELETE') THEN category
                             WHEN category IN ('EXCLUDE', 'EXCEPTION', 'NOT-FOR-TRANSFER', 'TRANSFER-GUILD') THEN 'EXCLUDE' END;
  SELECT GROUP_CONCAT(DISTINCT x.category SEPARATOR ', ') INTO v_bad FROM tmp_transfer_xml AS x WHERE x.execute_type IS NULL;
  IF v_bad IS NOT NULL THEN
    SET v_msg = LEFT(CONCAT('알 수 없는 분류 요소입니다: ', v_bad), 128);
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50002;
  END IF;

  SELECT GROUP_CONCAT(x.execute_type, ':', COALESCE(x.table_name, '(name 없음)') SEPARATOR ', ') INTO v_bad
  FROM   tmp_transfer_xml AS x
  WHERE  x.table_name IS NULL OR (x.execute_type <> 'EXCLUDE' AND x.key_column IS NULL) OR (x.execute_type = 'INSERT-BY-REFERRING' AND x.reffer_to IS NULL);
  IF v_bad IS NOT NULL THEN
    SET v_msg = LEFT(CONCAT('필수 속성이 없습니다 (name / EXCLUDE 외에는 key / REFERRING 은 reffer): ', v_bad), 128);
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50002;
  END IF;

  SELECT GROUP_CONCAT(d.name SEPARATOR ', ') INTO v_bad
  FROM  (SELECT CONCAT(x.execute_type, ':', x.table_name, '(', COALESCE(x.key_column, ''), ')') AS name FROM tmp_transfer_xml AS x GROUP BY name HAVING COUNT(*) > 1) AS d;
  IF v_bad IS NOT NULL THEN
    SET v_msg = LEFT(CONCAT('같은 규칙이 두 번 있습니다: ', v_bad), 128);
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50002;
  END IF;

  -- 3) 저장
  IF v_own_tx THEN START TRANSACTION; END IF;
  IF COALESCE(p_replace, TRUE) THEN
    DELETE FROM transfer_rule WHERE rule_set = v_rule_set;
    SET v_deleted = ROW_COUNT();
  END IF;

  UPDATE transfer_rule AS r
  JOIN   tmp_transfer_xml AS x ON r.table_name = x.table_name AND r.execute_type = x.execute_type AND r.key_column <=> x.key_column
  SET    r.where_and = x.where_and, r.replace_list = x.replace_list, r.merge_list = x.merge_list, r.merge_on = x.merge_on, r.init_list = x.init_list,
         r.reffer_to = x.reffer_to, r.owner_column = x.owner_column, r.description = x.description, r.updated = UTC_TIMESTAMP(3), r.updated_by = SESSION_USER()
  WHERE  r.rule_set = v_rule_set;
  SET v_updated = ROW_COUNT();

  INSERT INTO transfer_rule (rule_set, table_name, execute_type, key_column, where_and, replace_list, merge_list, merge_on, init_list, reffer_to, owner_column, description, updated_by)
  SELECT v_rule_set, x.table_name, x.execute_type, x.key_column, x.where_and, x.replace_list, x.merge_list, x.merge_on, x.init_list, x.reffer_to, x.owner_column, x.description, SESSION_USER()
  FROM   tmp_transfer_xml AS x
  WHERE  NOT EXISTS (SELECT 1 FROM transfer_rule AS r WHERE r.rule_set = v_rule_set AND r.table_name = x.table_name AND r.execute_type = x.execute_type AND r.key_column <=> x.key_column)
  ORDER  BY x.id;
  SET v_inserted = ROW_COUNT();
  IF v_own_tx THEN COMMIT; END IF;

  SELECT v_rule_set AS rule_set, v_deleted AS deleted_rules, v_updated AS updated_rules, v_inserted AS inserted_rules, (SELECT COUNT(*) FROM transfer_rule AS r WHERE r.rule_set = v_rule_set) AS total_rules;
END//
DELIMITER ;
