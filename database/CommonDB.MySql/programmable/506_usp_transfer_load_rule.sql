-- [Transfer] 규칙과 테이블 정보를 임시 테이블로 읽는다 (usp_transfer_check_rule · usp_transfer_build_meta_data 공통)
--   tmp_transfer_column : 이 DB 의 컬럼,  tmp_transfer_rule : 규칙 + 참조 단계(lvl. NULL = 대상이 없거나 순환),  tmp_transfer_list : 목록 속성
--   tmp_transfer_rule2  : 규칙의 사본 (한 문장에서 같은 임시 테이블을 두 번 쓸 수 없어서 둔다)
DROP PROCEDURE IF EXISTS usp_transfer_load_rule;

DELIMITER //
CREATE PROCEDURE usp_transfer_load_rule(IN p_rule_set VARCHAR(100))
BEGIN
  DECLARE v_lvl   INT DEFAULT 0;
  DECLARE v_rows  INT DEFAULT 1;
  DECLARE v_id    INT;
  DECLARE v_msg   VARCHAR(128);
  DECLARE v_replace, v_merge, v_init  TEXT;

  IF NOT EXISTS (SELECT 1 FROM transfer_rule AS r WHERE r.rule_set = p_rule_set) THEN
    SET v_msg = LEFT(CONCAT('등록된 규칙이 없습니다: ', COALESCE(p_rule_set, 'NULL')), 128);
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50003;
  END IF;

  CALL usp_transfer_table_schema(NULL, FALSE);

  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_rule, tmp_transfer_rule2, tmp_transfer_list;
  CREATE TEMPORARY TABLE tmp_transfer_rule (
    rule_id INT NOT NULL PRIMARY KEY, table_name VARCHAR(64) NOT NULL, execute_type VARCHAR(30) NOT NULL, key_column VARCHAR(64), where_and TEXT, replace_list TEXT, merge_list TEXT, merge_on TEXT, init_list TEXT,
    reffer_to VARCHAR(64), owner_rule VARCHAR(64), owner_column VARCHAR(64), has_table BOOLEAN NOT NULL, has_reffer BOOLEAN NOT NULL DEFAULT FALSE, lvl INT NULL
  ) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;
  CREATE TEMPORARY TABLE tmp_transfer_rule2 LIKE tmp_transfer_rule;
  CREATE TEMPORARY TABLE tmp_transfer_list (rule_id INT NOT NULL, src VARCHAR(10) NOT NULL, ordinal INT NOT NULL, item TEXT, column_name VARCHAR(200), expression TEXT, is_valid BOOLEAN NOT NULL, PRIMARY KEY (rule_id, src, ordinal))
    ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;

  INSERT INTO tmp_transfer_rule (rule_id, table_name, execute_type, key_column, where_and, replace_list, merge_list, merge_on, init_list, reffer_to, owner_rule, owner_column, has_table, lvl)
  SELECT r.rule_id, r.table_name, r.execute_type, r.key_column, r.where_and, r.replace_list, r.merge_list, r.merge_on, r.init_list, r.reffer_to, r.owner_column,
         COALESCE(r.owner_column, IF(r.execute_type IN ('INSERT-BY-OWNER', 'MERGE'), r.key_column, NULL)),
         EXISTS (SELECT 1 FROM tmp_transfer_column AS c WHERE c.table_name = r.table_name), IF(r.execute_type <> 'INSERT-BY-REFERRING', 0, NULL)
  FROM   transfer_rule AS r
  WHERE  r.rule_set = p_rule_set;

  -- 목록 속성
  SELECT MIN(r.rule_id) INTO v_id FROM tmp_transfer_rule AS r;
  WHILE v_id IS NOT NULL DO
    SELECT r.replace_list, r.merge_list, IF(UPPER(TRIM(r.init_list)) = 'DELETE', NULL, r.init_list) INTO v_replace, v_merge, v_init FROM tmp_transfer_rule AS r WHERE r.rule_id = v_id;
    CALL usp_transfer_split_list(v_replace, v_id, 'replace');
    CALL usp_transfer_split_list(v_merge, v_id, 'merge');
    CALL usp_transfer_split_list(v_init, v_id, 'init');
    SELECT MIN(r.rule_id) INTO v_id FROM tmp_transfer_rule AS r WHERE r.rule_id > v_id;
  END WHILE;

  -- 참조 단계: 대상 테이블의 규칙이 모두 매겨진 것부터
  INSERT INTO tmp_transfer_rule2 SELECT * FROM tmp_transfer_rule;
  UPDATE tmp_transfer_rule AS r
  SET    r.has_reffer = r.execute_type = 'INSERT-BY-REFERRING' AND EXISTS (SELECT 1 FROM tmp_transfer_rule2 AS t WHERE t.table_name = r.reffer_to AND t.execute_type <> 'EXCLUDE');
  WHILE v_rows > 0 DO
    SET v_lvl = v_lvl + 1;
    UPDATE tmp_transfer_rule AS r
    SET    r.lvl = v_lvl
    WHERE  r.lvl IS NULL AND r.has_reffer AND NOT EXISTS (SELECT 1 FROM tmp_transfer_rule2 AS t WHERE t.table_name = r.reffer_to AND t.execute_type <> 'EXCLUDE' AND t.lvl IS NULL);
    SET v_rows = ROW_COUNT();
    DELETE FROM tmp_transfer_rule2;
    INSERT INTO tmp_transfer_rule2 SELECT * FROM tmp_transfer_rule;
  END WHILE;
END//

DELIMITER ;