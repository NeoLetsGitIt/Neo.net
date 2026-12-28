-- [Transfer] 이전 규칙 검사 (규칙 ↔ 이 DB 의 스키마)   (SQL Server: dbo.uspTransferCheckRule)
--   문제마다 한 행 (임시 테이블 tmp_transfer_issue). 행이 없으면 문제 없음.
--     UNLISTED    : DB 에 있는데 규칙에 없는 테이블 (p_check_unlisted NULL = TRUE. 옮기지 않을 테이블은 EXCLUDE 로 등록. 프레임워크 표 config_* log_* transfer_* schemaversions 는 뺀다)
--     NO_TABLE    : 규칙에 있는데 DB 에 없는 테이블 (EXCLUDE 제외)
--     NO_COLUMN   : key / owner / replace / merge / init 에 쓴 컬럼이 없음
--     BAD_LIST    : 목록 속성 형식 오류, 알 수 없는 merge 함수, 분류에 맞지 않는 속성
--     BAD_REFFER  : reffer 대상 규칙이 없음 / 대상 테이블의 첫 PK 컬럼이 정수형이 아님
--     REFFER_LOOP : 참조가 순환함
--     NO_PK       : INSERT-BY-REFERRING / MERGE(merge_on 없음) 인데 PK 가 없음
--     BAD_TYPE    : 옮길 수 없는 컬럼 타입 (공간 타입)
--   오류: CF003 규칙 없음
DROP PROCEDURE IF EXISTS usp_transfer_check_rule;
DROP PROCEDURE IF EXISTS usp_transfer_find_issue;

DELIMITER //
CREATE PROCEDURE usp_transfer_find_issue(IN p_rule_set VARCHAR(100), IN p_check_unlisted BOOLEAN)
BEGIN
  CALL usp_transfer_load_rule(p_rule_set);

  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_issue;
  CREATE TEMPORARY TABLE tmp_transfer_issue (issue_type VARCHAR(20) NOT NULL, table_name VARCHAR(64), execute_type VARCHAR(30), detail TEXT) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;

  IF COALESCE(p_check_unlisted, TRUE) THEN
    INSERT INTO tmp_transfer_issue
    SELECT DISTINCT 'UNLISTED', c.table_name, NULL, '규칙에 없는 테이블 (옮기지 않으면 EXCLUDE 로 등록)' FROM tmp_transfer_column AS c
    WHERE  NOT c.table_name REGEXP '^(config_|log_|transfer_|schemaversions$)' AND NOT EXISTS (SELECT 1 FROM tmp_transfer_rule AS r WHERE r.table_name = c.table_name);
  END IF;

  INSERT INTO tmp_transfer_issue
  SELECT 'NO_TABLE', r.table_name, r.execute_type, CONCAT('DB 에 없는 테이블: ', DATABASE()) FROM tmp_transfer_rule AS r WHERE NOT r.has_table AND r.execute_type <> 'EXCLUDE';

  INSERT INTO tmp_transfer_issue
  SELECT 'NO_COLUMN', r.table_name, r.execute_type, CONCAT('key 컬럼이 없음: ', r.key_column) FROM tmp_transfer_rule AS r
  WHERE  r.has_table AND r.execute_type <> 'EXCLUDE' AND NOT EXISTS (SELECT 1 FROM tmp_transfer_column AS c WHERE c.table_name = r.table_name AND c.column_name = r.key_column);
  INSERT INTO tmp_transfer_issue
  SELECT 'NO_COLUMN', r.table_name, r.execute_type, CONCAT('owner 컬럼이 없음: ', r.owner_rule) FROM tmp_transfer_rule AS r
  WHERE  r.has_table AND r.execute_type <> 'EXCLUDE' AND r.owner_rule IS NOT NULL AND NOT EXISTS (SELECT 1 FROM tmp_transfer_column AS c WHERE c.table_name = r.table_name AND c.column_name = r.owner_rule);
  INSERT INTO tmp_transfer_issue
  SELECT 'NO_COLUMN', r.table_name, r.execute_type, CONCAT(l.src, ' 컬럼이 없음: ', l.column_name) FROM tmp_transfer_list AS l JOIN tmp_transfer_rule AS r ON r.rule_id = l.rule_id
  WHERE  l.is_valid AND r.has_table AND NOT EXISTS (SELECT 1 FROM tmp_transfer_column AS c WHERE c.table_name = r.table_name AND c.column_name = l.column_name);

  INSERT INTO tmp_transfer_issue
  SELECT 'BAD_LIST', r.table_name, r.execute_type, CONCAT(l.src, IF(l.is_valid, ' 함수는 SUM / LEAST / GREATEST 만 가능: ', ' 항목 형식 오류 (col:식): '), l.item)
  FROM   tmp_transfer_list AS l JOIN tmp_transfer_rule AS r ON r.rule_id = l.rule_id
  WHERE  NOT l.is_valid OR (l.src = 'merge' AND UPPER(l.expression) NOT IN ('SUM', 'LEAST', 'GREATEST'));
  INSERT INTO tmp_transfer_issue
  SELECT 'BAD_LIST', r.table_name, r.execute_type, 'merge / merge_on / init 은 MERGE 에서만 사용' FROM tmp_transfer_rule AS r WHERE r.execute_type <> 'MERGE' AND COALESCE(r.merge_list, r.merge_on, r.init_list) IS NOT NULL;
  INSERT INTO tmp_transfer_issue
  SELECT 'BAD_LIST', r.table_name, r.execute_type, 'reffer 는 INSERT-BY-REFERRING 에서만 사용' FROM tmp_transfer_rule AS r WHERE r.execute_type <> 'INSERT-BY-REFERRING' AND r.reffer_to IS NOT NULL;
  INSERT INTO tmp_transfer_issue
  SELECT 'BAD_LIST', r.table_name, r.execute_type, 'replace / owner 는 옮기는 분류(INSERT-* / MERGE)에서만 사용' FROM tmp_transfer_rule AS r WHERE r.execute_type IN ('DELETE', 'EXCLUDE') AND COALESCE(r.replace_list, r.owner_rule) IS NOT NULL;

  INSERT INTO tmp_transfer_issue
  SELECT 'BAD_REFFER', r.table_name, r.execute_type, CONCAT('reffer 대상 규칙이 없음 (EXCLUDE 제외): ', r.reffer_to) FROM tmp_transfer_rule AS r WHERE r.execute_type = 'INSERT-BY-REFERRING' AND NOT r.has_reffer;
  INSERT INTO tmp_transfer_issue
  SELECT DISTINCT 'BAD_REFFER', t.table_name, t.execute_type, CONCAT('참조되는 테이블의 첫 PK 컬럼이 없거나 정수형이 아님 (참조 키는 BIGINT): ', COALESCE(CONCAT(c.column_name, ' ', c.data_type), 'PK 없음'))
  FROM   tmp_transfer_rule AS r
  JOIN   tmp_transfer_rule2 AS t ON t.table_name = r.reffer_to AND t.execute_type <> 'EXCLUDE' AND t.has_table
  LEFT   JOIN tmp_transfer_column AS c ON c.table_name = t.table_name AND c.pk_ordinal = 1
  WHERE  r.has_reffer AND COALESCE(c.data_type, '') NOT IN ('bigint', 'int', 'mediumint', 'smallint', 'tinyint');
  INSERT INTO tmp_transfer_issue
  SELECT 'REFFER_LOOP', r.table_name, r.execute_type, CONCAT('참조가 순환함: ', r.reffer_to) FROM tmp_transfer_rule AS r WHERE r.lvl IS NULL AND r.has_reffer;

  INSERT INTO tmp_transfer_issue
  SELECT 'NO_PK', r.table_name, r.execute_type, CONCAT('PK 가 없어 MERGE 조건을 만들 수 없음', IF(r.execute_type = 'MERGE', ' (merge_on 지정 필요)', '')) FROM tmp_transfer_rule AS r
  WHERE  r.has_table AND (r.execute_type = 'INSERT-BY-REFERRING' OR (r.execute_type = 'MERGE' AND r.merge_on IS NULL))
  AND    NOT EXISTS (SELECT 1 FROM tmp_transfer_column AS c WHERE c.table_name = r.table_name AND c.pk_ordinal IS NOT NULL);
  INSERT INTO tmp_transfer_issue
  SELECT DISTINCT 'BAD_TYPE', r.table_name, r.execute_type, CONCAT('옮길 수 없는 컬럼 타입: ', c.column_name, ' ', c.data_type) FROM tmp_transfer_rule AS r JOIN tmp_transfer_column AS c ON c.table_name = r.table_name
  WHERE  r.execute_type NOT IN ('DELETE', 'EXCLUDE') AND NOT c.is_supported AND NOT c.is_computed;
END//

CREATE PROCEDURE usp_transfer_check_rule(IN p_rule_set VARCHAR(100), IN p_check_unlisted BOOLEAN)
BEGIN
  CALL usp_transfer_find_issue(p_rule_set, p_check_unlisted);
  SELECT i.* FROM tmp_transfer_issue AS i ORDER BY i.issue_type, i.table_name, i.execute_type, i.detail;
END//

DELIMITER ;