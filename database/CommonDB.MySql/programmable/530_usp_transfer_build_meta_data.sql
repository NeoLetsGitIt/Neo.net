-- [Transfer] 규칙으로 이전 쿼리를 만들어 transfer_meta_data 에 저장 (rule_set 통째로 교체)   (SQL Server: dbo.uspTransferBuildMetaData)
--   1) 규칙을 검사한다. 문제가 있으면 status = 'RULE_ISSUE' 행들을 돌려주고 저장하지 않는다.
--   2) 규칙마다 export / reffer / import / clean 쿼리를 만든다. 컬럼은 생성(GENERATED) 컬럼을 뺀 전부.
--        JSON 안의 표현: BINARY · BLOB 은 16진수, BIT 는 숫자, DECIMAL 과 JSON 컬럼은 문자열 (정밀도와 모양을 지키려고)
--        AUTO_INCREMENT 컬럼: 다른 규칙이 참조하지 않는 INSERT-* 테이블은 그 컬럼을 빼고 넣어 대상에서 새 값을 받는다. 참조되는 테이블이나 MERGE 는 값을 지킨다.
--        MERGE 문이 없어서 MERGE / INSERT-BY-REFERRING 은 UPDATE ... JOIN 다음에 없는 행만 INSERT 한다 (두 문장은 ';;' 줄로 나눈다).
--        MERGE 의 SUM 은 숫자면 더하고(NULL = 0), 날짜면 원본의 남은 시간(원본 - 지금(UTC), 0 이상)을 대상에 더한다.
--   3) 만든 쿼리를 빈 범위로 실제 실행하고 되돌려 오류를 잡는다. 실패하면 'BUILD_ERROR' 행들을 돌려주고 저장하지 않는다.
--   p_debug = TRUE 면 만든 쿼리를 'DEBUG' 행으로 보여주고 저장하지 않는다.  성공은 'BUILT' 한 행.
--   트랜잭션 안에서 부르지 않는다.   인자: p_check_unlisted NULL = TRUE   오류: CF003 규칙 없음
DROP PROCEDURE IF EXISTS usp_transfer_build_meta_data;

DELIMITER //
CREATE PROCEDURE usp_transfer_build_meta_data(
  IN p_rule_set        VARCHAR(100),
  IN p_check_unlisted  BOOLEAN,
  IN p_debug           BOOLEAN
)
proc: BEGIN
  DECLARE v_idx, v_count, v_no  INT DEFAULT 0;
  DECLARE v_rule_id, v_lvl  INT;
  DECLARE v_table, v_key, v_reffer_to, v_owner  VARCHAR(64);
  DECLARE v_type      VARCHAR(30);
  DECLARE v_obj       VARCHAR(300);
  DECLARE v_and, v_on_rule, v_init  TEXT;
  DECLARE v_where, v_json, v_cols, v_cols_new, v_sel_new, v_paths, v_casts, v_sel, v_src, v_upd, v_on, v_source  LONGTEXT;
  DECLARE v_pk1       VARCHAR(300);
  DECLARE v_identity, v_reffered  BOOLEAN;
  DECLARE v_export, v_reffer, v_import, v_check, v_clean, v_cleanchk, v_query  LONGTEXT;
  DECLARE v_rows      BIGINT;
  DECLARE v_name      VARCHAR(30);
  DECLARE v_error     TEXT;
  DECLARE v_gcm       BIGINT UNSIGNED DEFAULT @@session.group_concat_max_len;
  DECLARE v_tz        VARCHAR(64) DEFAULT @@session.time_zone;

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    ROLLBACK;
    SET SESSION group_concat_max_len = v_gcm, SESSION time_zone = v_tz;
    RESIGNAL;
  END;

  CALL usp_transfer_find_issue(p_rule_set, p_check_unlisted);
  IF EXISTS (SELECT 1 FROM tmp_transfer_issue) THEN
    SELECT 'RULE_ISSUE' AS status, i.issue_type, i.table_name, i.execute_type, NULL AS query_name, i.detail, NULL AS query FROM tmp_transfer_issue AS i ORDER BY i.issue_type, i.table_name, i.execute_type, i.detail;
    LEAVE proc;
  END IF;

  SET SESSION group_concat_max_len = 1073741824, SESSION time_zone = '+00:00';
  CALL usp_transfer_load_keys(NULL);
  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_meta, tmp_transfer_order, tmp_transfer_work, tmp_transfer_debug;
  CREATE TEMPORARY TABLE tmp_transfer_meta LIKE transfer_meta_data;
  CREATE TEMPORARY TABLE tmp_transfer_order (idx INT NOT NULL AUTO_INCREMENT PRIMARY KEY, rule_id INT NOT NULL) ENGINE = InnoDB;
  CREATE TEMPORARY TABLE tmp_transfer_work (
    column_id INT NOT NULL PRIMARY KEY, column_name VARCHAR(64), q VARCHAR(300), data_type VARCHAR(64), column_type TEXT, num_precision INT, num_scale INT, is_identity BOOLEAN, pk_ordinal INT, rep TEXT, mrg VARCHAR(20)
  ) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;
  CREATE TEMPORARY TABLE tmp_transfer_debug (seq INT NOT NULL AUTO_INCREMENT PRIMARY KEY, status VARCHAR(20), table_name VARCHAR(64), execute_type VARCHAR(30), query_name VARCHAR(30), detail TEXT, query LONGTEXT)
    ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;

  INSERT INTO tmp_transfer_order (rule_id) SELECT r.rule_id FROM tmp_transfer_rule AS r WHERE r.execute_type <> 'EXCLUDE' ORDER BY r.lvl, r.table_name, r.key_column, r.execute_type;
  SELECT COUNT(*) INTO v_count FROM tmp_transfer_order;

  WHILE v_idx < v_count DO
    SET v_idx = v_idx + 1;
    SELECT r.rule_id, r.table_name, r.execute_type, r.key_column, r.where_and, r.merge_on, TRIM(r.init_list), r.reffer_to, r.owner_column, r.lvl, ufn_quote_name(r.table_name),
           EXISTS (SELECT 1 FROM tmp_transfer_rule2 AS x WHERE x.execute_type = 'INSERT-BY-REFERRING' AND x.reffer_to = r.table_name)
    INTO   v_rule_id, v_table, v_type, v_key, v_and, v_on_rule, v_init, v_reffer_to, v_owner, v_lvl, v_obj, v_reffered
    FROM   tmp_transfer_order AS o JOIN tmp_transfer_rule AS r ON r.rule_id = o.rule_id WHERE o.idx = v_idx;
    SET v_export = NULL, v_reffer = NULL, v_import = NULL, v_check = NULL, v_clean = NULL, v_cleanchk = NULL;

    -- 범위 조건
    SET v_where = CONCAT(' WHERE ', ufn_quote_name(v_key), ' ',
                         CASE WHEN v_type IN ('INSERT-BY-KEY', 'DELETE') THEN 'IN (SELECT key_value FROM tmp_transfer_key)'
                              WHEN v_type = 'INSERT-BY-REFERRING' THEN CONCAT('IN (SELECT key_value FROM tmp_transfer_ref_key WHERE table_name = ', QUOTE(v_reffer_to), ')')
                              ELSE '= @OwnerKey' END,
                         COALESCE(CONCAT(' AND (', v_and, ')'), ''));

    -- 컬럼
    DELETE FROM tmp_transfer_work;
    INSERT INTO tmp_transfer_work (column_id, column_name, q, data_type, column_type, num_precision, num_scale, is_identity, pk_ordinal)
    SELECT c.column_id, c.column_name, ufn_quote_name(c.column_name), c.data_type, c.column_type, c.num_precision, c.num_scale, c.is_identity, c.pk_ordinal FROM tmp_transfer_column AS c WHERE c.table_name = v_table AND NOT c.is_computed;
    UPDATE tmp_transfer_work AS w JOIN tmp_transfer_list AS l ON l.rule_id = v_rule_id AND l.src = 'replace' AND l.column_name = w.column_name SET w.rep = l.expression;
    UPDATE tmp_transfer_work AS w JOIN tmp_transfer_list AS l ON l.rule_id = v_rule_id AND l.src = 'merge' AND l.column_name = w.column_name SET w.mrg = UPPER(l.expression);

    SELECT GROUP_CONCAT(QUOTE(w.column_name), ', ', CASE WHEN w.data_type IN ('binary', 'varbinary', 'tinyblob', 'blob', 'mediumblob', 'longblob') THEN CONCAT('HEX(', w.q, ')')
                                                         WHEN w.data_type IN ('bit', 'year') THEN CONCAT(w.q, ' + 0')
                                                         WHEN w.data_type IN ('tinyint', 'smallint', 'mediumint', 'int', 'bigint', 'float', 'double') THEN w.q
                                                         WHEN w.data_type LIKE '%text' THEN CONCAT('CONCAT(', w.q, ', '''')')   -- MariaDB 의 JSON 컬럼(longtext)이 문서 안에 풀려 들어가지 않게
                                                         WHEN w.data_type IN ('char', 'varchar') THEN w.q
                                                         ELSE CONCAT('CAST(', w.q, ' AS CHAR)') END ORDER BY w.column_id SEPARATOR ', '),
           GROUP_CONCAT(w.q ORDER BY w.column_id SEPARATOR ', '),
           GROUP_CONCAT(IF(w.is_identity, NULL, w.q) ORDER BY w.column_id SEPARATOR ', '),
           GROUP_CONCAT(CONCAT('source.', w.q) ORDER BY w.column_id SEPARATOR ', '),
           GROUP_CONCAT(CONCAT('c', w.column_id, ' LONGTEXT PATH ', QUOTE(CONCAT('$.', JSON_QUOTE(w.column_name))), ' ERROR ON ERROR') ORDER BY w.column_id SEPARATOR ', '),
           GROUP_CONCAT(CASE WHEN w.data_type IN ('binary', 'varbinary', 'tinyblob', 'blob', 'mediumblob', 'longblob') THEN CONCAT('UNHEX(j.c', w.column_id, ')')
                             WHEN w.data_type IN ('tinyint', 'smallint', 'mediumint', 'int', 'bigint', 'bit', 'year') THEN CONCAT('CAST(j.c', w.column_id, ' AS ', IF(w.data_type = 'bit' OR w.column_type LIKE '%unsigned%', 'UNSIGNED', 'SIGNED'), ')')
                             WHEN w.data_type = 'decimal' THEN CONCAT('CAST(j.c', w.column_id, ' AS DECIMAL(', w.num_precision, ', ', w.num_scale, '))')
                             WHEN w.data_type IN ('float', 'double') THEN CONCAT('(j.c', w.column_id, ' + 0e0)')
                             WHEN w.data_type IN ('datetime', 'timestamp') THEN CONCAT('CAST(j.c', w.column_id, ' AS DATETIME(6))')
                             WHEN w.data_type = 'date' THEN CONCAT('CAST(j.c', w.column_id, ' AS DATE)')
                             WHEN w.data_type = 'time' THEN CONCAT('CAST(j.c', w.column_id, ' AS TIME(6))')
                             ELSE CONCAT('j.c', w.column_id) END, ' AS ', w.q ORDER BY w.column_id SEPARATOR ', '),
           GROUP_CONCAT(CASE WHEN w.rep IS NOT NULL THEN CONCAT('(', w.rep, ') AS ', w.q)
                             WHEN w.column_name = v_owner THEN CONCAT('COALESCE(@NewOwnerKey, ', w.q, ') AS ', w.q)
                             ELSE w.q END ORDER BY w.column_id SEPARATOR ', '),
           GROUP_CONCAT(IF(w.pk_ordinal IS NOT NULL OR w.is_identity, NULL, CONCAT('target.', w.q, ' = ',
                        CASE w.mrg WHEN 'SUM' THEN IF(w.data_type IN ('datetime', 'timestamp', 'date'),
                                       CONCAT('IF(source.', w.q, ' > UTC_TIMESTAMP(6), COALESCE(target.', w.q, ', UTC_TIMESTAMP(6)) + INTERVAL TIMESTAMPDIFF(MICROSECOND, UTC_TIMESTAMP(6), source.', w.q, ') MICROSECOND, target.', w.q, ')'),
                                       CONCAT('COALESCE(target.', w.q, ', 0) + COALESCE(source.', w.q, ', 0)'))
                                   WHEN 'LEAST' THEN CONCAT('LEAST(COALESCE(target.', w.q, ', source.', w.q, '), COALESCE(source.', w.q, ', target.', w.q, '))')
                                   WHEN 'GREATEST' THEN CONCAT('GREATEST(COALESCE(target.', w.q, ', source.', w.q, '), COALESCE(source.', w.q, ', target.', w.q, '))')
                                   ELSE CONCAT('source.', w.q) END)) ORDER BY w.column_id SEPARATOR ', '),
           GROUP_CONCAT(IF(w.pk_ordinal IS NULL, NULL, CONCAT('target.', w.q, ' = source.', w.q)) ORDER BY w.pk_ordinal SEPARATOR ' AND '),
           MAX(IF(w.pk_ordinal = 1, w.q, NULL)), MAX(w.is_identity)
    INTO   v_json, v_cols, v_cols_new, v_src, v_paths, v_casts, v_sel, v_upd, v_on, v_pk1, v_identity
    FROM   tmp_transfer_work AS w;

    SET v_source = CONCAT('SELECT ', v_sel, ' FROM (SELECT ', v_casts, ' FROM JSON_TABLE(@JsonData, ''$[*]'' COLUMNS (', v_paths, ')) AS j) AS src');

    IF v_type <> 'DELETE' THEN
      SET v_export = CONCAT('SELECT JSON_ARRAYAGG(JSON_OBJECT(', v_json, ')) INTO @JsonOut FROM ', v_obj, v_where);
      SET v_check = CONCAT('SELECT COUNT(*) INTO @RowCount FROM (', v_source, ') AS x');

      IF v_type <> 'MERGE' AND v_identity AND NOT v_reffered AND v_cols_new IS NOT NULL THEN
        SET v_import = CONCAT('INSERT INTO ', v_obj, ' (', v_cols_new, ') SELECT ', v_cols_new, ' FROM (', v_source, ') AS x');
      ELSEIF v_type IN ('INSERT-BY-KEY', 'INSERT-BY-OWNER') THEN
        SET v_import = CONCAT('INSERT INTO ', v_obj, ' (', v_cols, ') ', v_source);
      ELSE
        SET v_on = IF(v_type = 'MERGE' AND v_on_rule IS NOT NULL, CONCAT('(', v_on_rule, ')'), v_on);
        SET v_import = CONCAT(COALESCE(CONCAT('UPDATE ', v_obj, ' AS target JOIN (', v_source, ') AS source ON ', v_on, ' SET ', v_upd, '\n;;\n'), ''),
                              'INSERT INTO ', v_obj, ' (', v_cols, ') SELECT ', v_src, ' FROM (', v_source, ') AS source WHERE NOT EXISTS (SELECT 1 FROM ', v_obj, ' AS target WHERE ', v_on, ')');
      END IF;
    END IF;

    -- 참조되는 테이블: 첫 PK 값을 모은다 (tmp_transfer_ref_new → 실행하는 쪽이 tmp_transfer_ref_key 로 옮긴다)
    IF v_reffered THEN
      SET v_reffer = CONCAT('INSERT IGNORE INTO tmp_transfer_ref_new (key_value) SELECT ', v_pk1, ' FROM ', v_obj, v_where);
    END IF;

    -- 원본 정리
    IF v_type <> 'MERGE' OR UPPER(v_init) = 'DELETE' THEN
      SET v_clean = CONCAT('DELETE FROM ', v_obj, v_where);
    ELSEIF v_init IS NOT NULL THEN
      SELECT CONCAT('UPDATE ', v_obj, ' SET ', GROUP_CONCAT(ufn_quote_name(l.column_name), ' = ', l.expression ORDER BY l.ordinal SEPARATOR ', '), v_where) INTO v_clean FROM tmp_transfer_list AS l WHERE l.rule_id = v_rule_id AND l.src = 'init' AND l.is_valid;
    END IF;
    IF v_clean IS NOT NULL THEN
      SET v_cleanchk = CONCAT('SELECT COUNT(*) INTO @RowCount FROM ', v_obj, v_where);
    END IF;

    INSERT INTO tmp_transfer_meta (rule_set, process_idx, data_key, execute_type, key_column, reffer_table, process_level, query_export, query_reffer, query_import, query_import_check, query_clean, query_clean_check, built_by)
    VALUES (p_rule_set, v_idx, v_table, v_type, v_key, v_reffer_to, v_lvl, v_export, v_reffer, v_import, v_check, v_clean, v_cleanchk, SESSION_USER());
  END WHILE;

  -- 빈 범위로 실행해서 검증 (쓰기는 되돌린다)
  SET @OwnerKey = NULL, @NewOwnerKey = NULL, @Options = NULL, @JsonData = '[]';
  START TRANSACTION;
  SET v_idx = 0;
  WHILE v_idx < v_count DO
    SET v_idx = v_idx + 1, v_no = 0;
    WHILE v_no < 6 DO
      SET v_no = v_no + 1;
      SELECT m.data_key, m.execute_type, CASE v_no WHEN 1 THEN m.query_export WHEN 2 THEN m.query_reffer WHEN 3 THEN m.query_import_check WHEN 4 THEN m.query_import WHEN 5 THEN m.query_clean_check ELSE m.query_clean END,
             ELT(v_no, 'query_export', 'query_reffer', 'query_import_check', 'query_import', 'query_clean_check', 'query_clean')
      INTO   v_table, v_type, v_query, v_name FROM tmp_transfer_meta AS m WHERE m.process_idx = v_idx;
      IF v_query IS NOT NULL THEN
        IF p_debug THEN
          INSERT INTO tmp_transfer_debug (status, table_name, execute_type, query_name, detail, query) SELECT 'DEBUG', v_table, v_type, v_name, CONCAT('process_idx ', v_idx, ' / level ', m.process_level), v_query FROM tmp_transfer_meta AS m WHERE m.process_idx = v_idx;
        END IF;
        BEGIN
          DECLARE EXIT HANDLER FOR SQLEXCEPTION
          BEGIN
            GET DIAGNOSTICS CONDITION 1 v_error = MESSAGE_TEXT;
            INSERT INTO tmp_transfer_debug (status, table_name, execute_type, query_name, detail, query) VALUES ('BUILD_ERROR', v_table, v_type, v_name, v_error, v_query);
          END;
          CALL usp_transfer_run_query(v_query, v_rows);
        END;
      END IF;
    END WHILE;
  END WHILE;

  IF p_debug OR EXISTS (SELECT 1 FROM tmp_transfer_debug AS d WHERE d.status = 'BUILD_ERROR') THEN
    SELECT d.status, IF(d.status = 'BUILD_ERROR', d.status, NULL) AS issue_type, d.table_name, d.execute_type, d.query_name, d.detail, d.query FROM tmp_transfer_debug AS d ORDER BY d.status, d.seq;
    ROLLBACK;
  ELSE
    -- 임시 테이블도 ROLLBACK 되므로 검증에서 쓴 것이 없다는 것을 이용해 그대로 이어서 저장한다 (빈 범위라 바뀐 행이 없다)
    DELETE FROM transfer_meta_data WHERE rule_set = p_rule_set;
    INSERT INTO transfer_meta_data SELECT * FROM tmp_transfer_meta;
    COMMIT;
    SELECT 'BUILT' AS status, NULL AS issue_type, NULL AS table_name, NULL AS execute_type, NULL AS query_name,
           CONCAT('tables ', COUNT(*), ' / export ', COUNT(m.query_export), ' / reffer ', COUNT(m.query_reffer), ' / import ', COUNT(m.query_import), ' / clean ', COUNT(m.query_clean), ' / max level ', MAX(m.process_level)) AS detail, NULL AS query
    FROM   tmp_transfer_meta AS m;
  END IF;
  SET SESSION group_concat_max_len = v_gcm, SESSION time_zone = v_tz;
  SET @JsonData = NULL, @JsonOut = NULL, @RowCount = NULL;
END//

DELIMITER ;