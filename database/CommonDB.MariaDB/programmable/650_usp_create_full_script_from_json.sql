DELIMITER //
-- [Model] 명세 문서로 개체 생성 스크립트를 만들고, 대상 DB 를 주면 거기에 만든다   (SQL Server: dbo.uspCreateFullScriptFromXml)
--   p_target_catalog_name = NULL 이면 스크립트만 만든다 (status = 'SCRIPT').  지정하면 같은 서버의 그 DB(빈 DB 전제)에 만든다.
--   순서(phase): 40 SEQUENCE  45 FUNCTION  50 TABLE(인덱스 포함)  55 VIEW  70 FOREIGN_KEY  80 CHECK  85 PROCEDURE  90 TRIGGER  97 EVENT
--   의존성 때문에 실패한 문장은 다음 패스에서 다시 시도하고, 한 패스에서 아무것도 성공하지 못하면 멈춘다.  DEFINER 는 실행한 계정이 된다.
--   본문에 역슬래시가 있는 트리거는 원문을 알 수 없어서 status = 'MANUAL' 로 돌려준다 (usp_get_schema_object_by_type 참고).
--   결과: 실행한 순서대로 (실패는 뒤에, status = 'FAILED').   오류: CF002 문서 없음, CF003 대상 DB 없음
CREATE OR REPLACE PROCEDURE usp_create_full_script_from_json(IN p_schema LONGTEXT, IN p_target_catalog_name VARCHAR(64))
BEGIN
  DECLARE v_pre    VARCHAR(200) DEFAULT COALESCE(CONCAT(ufn_quote_name(p_target_catalog_name), '.'), '');
  DECLARE v_id     INT;
  DECLARE v_done   INT DEFAULT 1;
  DECLARE v_order  INT DEFAULT 0;
  DECLARE v_mode, v_text, v_msg  TEXT;
  DECLARE v_gcm    BIGINT UNSIGNED DEFAULT @@session.group_concat_max_len;
  DECLARE v_old    TEXT DEFAULT @@session.sql_mode;
  DECLARE v_fn     VARCHAR(300);
  DECLARE v_fn1, v_fn2  VARCHAR(500) CHARACTER SET utf8mb4 COLLATE utf8mb4_bin;     -- `fx`(  /  `대상`.`fx`(

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    SET SESSION group_concat_max_len = v_gcm, SESSION sql_mode = v_old;
    RESIGNAL;
  END;

  IF p_schema IS NULL OR NOT JSON_VALID(p_schema) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_schema 가 비어 있거나 JSON 이 아닙니다.', MYSQL_ERRNO = 50002;
  ELSEIF p_target_catalog_name IS NOT NULL AND NOT EXISTS (SELECT 1 FROM information_schema.SCHEMATA AS s WHERE s.SCHEMA_NAME = p_target_catalog_name) THEN
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = '대상 DB 가 없습니다.', MYSQL_ERRNO = 50003;
  END IF;
  SET SESSION group_concat_max_len = 1073741824;

  DROP TEMPORARY TABLE IF EXISTS tmp_model_statement, tmp_model_part, tmp_model_check;
  CREATE TEMPORARY TABLE tmp_model_statement (
    id INT NOT NULL AUTO_INCREMENT PRIMARY KEY, phase INT NOT NULL, object_type VARCHAR(30) NOT NULL, object_name VARCHAR(300) NOT NULL, statement LONGTEXT, sql_mode TEXT, status VARCHAR(10) NOT NULL DEFAULT 'SCRIPT', exec_order INT, message TEXT
  ) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_bin;
  CREATE TEMPORARY TABLE tmp_model_part (id INT NOT NULL AUTO_INCREMENT PRIMARY KEY, table_name VARCHAR(64) NOT NULL, line LONGTEXT, INDEX (table_name)) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_bin;
  CREATE TEMPORARY TABLE tmp_model_check (table_name VARCHAR(64), name VARCHAR(64), definition LONGTEXT, lvl VARCHAR(10), is_disabled INT, INDEX (table_name)) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_bin;
  INSERT INTO tmp_model_check
  SELECT j.* FROM JSON_TABLE(p_schema, '$.CHECK_CONSTRAINT_LIST[*]' COLUMNS (t VARCHAR(64) PATH '$.table_name', n VARCHAR(64) PATH '$.constraint_name', d LONGTEXT PATH '$.check_definition', l VARCHAR(10) PATH '$.level', x INT PATH '$.is_disabled')) AS j;

  INSERT INTO tmp_model_statement (phase, object_type, object_name, statement)
  SELECT 40, 'SEQUENCE', j.n, CONCAT('CREATE SEQUENCE ', v_pre, ufn_quote_name(j.n), ' START WITH ', j.st, ' MINVALUE ', j.mi, ' MAXVALUE ', j.ma, ' INCREMENT BY ', j.inc, ' CACHE ', j.ca, IF(j.cy, ' CYCLE', ' NOCYCLE'))
  FROM   JSON_TABLE(p_schema, '$.SEQUENCE_LIST[*]' COLUMNS (n VARCHAR(64) PATH '$.sequence_name', st BIGINT PATH '$.start_value', mi BIGINT PATH '$.minimum_value', ma BIGINT PATH '$.maximum_value', inc BIGINT PATH '$.increment', ca BIGINT PATH '$.cache_size', cy INT PATH '$.is_cycling')) AS j ORDER BY j.n;

  INSERT INTO tmp_model_statement (phase, object_type, object_name, statement, sql_mode)
  SELECT 45, 'FUNCTION', j.n, CONCAT('CREATE FUNCTION ', v_pre, ufn_quote_name(j.n), '(', j.a, ') RETURNS ', j.r, IF(j.dt, ' DETERMINISTIC', ' NOT DETERMINISTIC'), ' ', j.da, ' SQL SECURITY ', j.s, ' COMMENT ', QUOTE(COALESCE(j.c, '')), '\n', j.d), j.m
  FROM   JSON_TABLE(p_schema, '$.FUNCTION_LIST[*]' COLUMNS (n VARCHAR(64) PATH '$.function_name', a LONGTEXT PATH '$.arguments', r TEXT PATH '$.returns', dt INT PATH '$.is_deterministic', da VARCHAR(30) PATH '$.data_access', s VARCHAR(10) PATH '$.security_type', c TEXT PATH '$.comment', d LONGTEXT PATH '$.definition', m TEXT PATH '$.sql_mode')) AS j ORDER BY j.n;

  -- 테이블: 컬럼 줄 → 인덱스 줄 → 하나로
  INSERT INTO tmp_model_part (table_name, line)
  SELECT j.t, CONCAT('  ', ufn_quote_name(j.n), ' ', j.tp, COALESCE(CONCAT(' COLLATE ', j.col), ''),
                     IF(j.cd IS NOT NULL, CONCAT(' GENERATED ALWAYS AS (', j.cd, ')', IF(j.ps, ' STORED', ' VIRTUAL')), ''),
                     IF(j.cd IS NOT NULL, '', IF(j.nu, IF(j.tp LIKE 'timestamp%', ' NULL', ''), ' NOT NULL')),
                     COALESCE(CONCAT(' DEFAULT ', REPLACE(j.df, '`{db}`.', v_pre)), ''), COALESCE(CONCAT(' ', j.ou), ''), IF(j.ai, ' AUTO_INCREMENT', ''), IF(j.iv, ' INVISIBLE', ''), IF(COALESCE(j.c, '') <> '', CONCAT(' COMMENT ', QUOTE(j.c)), ''),
                     COALESCE(CONCAT(' CHECK (', k.definition, ')'), ''))
  FROM   JSON_TABLE(p_schema, '$.TABLE_COLUMN_LIST[*]' COLUMNS (t VARCHAR(64) PATH '$.table_name', o INT PATH '$.column_id', n VARCHAR(64) PATH '$.col_name', tp TEXT PATH '$.col_type', nu INT PATH '$.is_nullable', ai INT PATH '$.is_identity', col VARCHAR(64) PATH '$.collation_name',
                    ps INT PATH '$.is_persisted', cd LONGTEXT PATH '$.computed_definition', df LONGTEXT PATH '$.default_definition', ou VARCHAR(100) PATH '$.on_update', iv INT PATH '$.is_invisible', c TEXT PATH '$.comment')) AS j
  LEFT   JOIN tmp_model_check AS k ON k.lvl = 'Column' AND k.table_name = j.t AND k.name = j.n
  ORDER  BY j.t, j.o;
  INSERT INTO tmp_model_part (table_name, line)
  SELECT j.t, CONCAT('  ', CASE WHEN j.pk THEN 'PRIMARY KEY' WHEN j.tp IN ('FULLTEXT', 'SPATIAL') THEN CONCAT(j.tp, ' KEY ', ufn_quote_name(j.n)) ELSE CONCAT(IF(j.uq, 'UNIQUE KEY ', 'KEY '), ufn_quote_name(j.n)) END, ' (', j.d, ')',
                     IF(j.tp IN ('BTREE', 'HASH') AND NOT j.pk, CONCAT(' USING ', j.tp), ''), IF(COALESCE(j.c, '') <> '', CONCAT(' COMMENT ', QUOTE(j.c)), ''),
                     IF(j.x, ' IGNORED', ''))
  FROM   JSON_TABLE(p_schema, '$.INDEX_LIST[*]' COLUMNS (t VARCHAR(64) PATH '$.table_name', n VARCHAR(64) PATH '$.index_name', tp VARCHAR(20) PATH '$.type_desc', uq INT PATH '$.is_unique', pk INT PATH '$.is_primary_key', d LONGTEXT PATH '$.key_definition', x INT PATH '$.is_disabled', c TEXT PATH '$.comment')) AS j
  ORDER  BY j.t, j.pk DESC, j.uq DESC, j.n;
  INSERT INTO tmp_model_statement (phase, object_type, object_name, statement)
  SELECT 50, 'TABLE', j.n, CONCAT('CREATE TABLE ', v_pre, ufn_quote_name(j.n), ' (\n', p.body, '\n) ENGINE = ', j.e, COALESCE(CONCAT(' COLLATE = ', j.col), ''), IF(COALESCE(j.o, '') <> '', CONCAT(' ', j.o), ''),
                                  IF(COALESCE(j.c, '') <> '', CONCAT(' COMMENT = ', QUOTE(j.c)), ''), IF(COALESCE(j.v, 0), ' WITH SYSTEM VERSIONING', ''), COALESCE(CONCAT('\n', j.p), ''))
  FROM   JSON_TABLE(p_schema, '$.TABLE_LIST[*]' COLUMNS (n VARCHAR(64) PATH '$.table_name', e VARCHAR(64) PATH '$.engine', col VARCHAR(64) PATH '$.collation_name', o TEXT PATH '$.options', p LONGTEXT PATH '$.partition_definition', c TEXT PATH '$.comment', v INT PATH '$.is_system_versioned')) AS j
  JOIN  (SELECT t.table_name, GROUP_CONCAT(t.line ORDER BY t.id SEPARATOR ',\n') AS body FROM tmp_model_part AS t GROUP BY t.table_name) AS p ON p.table_name = j.n
  ORDER  BY j.n;

  INSERT INTO tmp_model_statement (phase, object_type, object_name, statement)
  SELECT 55, 'VIEW', j.n, CONCAT('CREATE SQL SECURITY ', j.s, ' VIEW ', v_pre, ufn_quote_name(j.n), ' AS ', REPLACE(j.d, '`{db}`.', v_pre), IF(j.k = 'NONE', '', CONCAT(' WITH ', j.k, ' CHECK OPTION')))
  FROM   JSON_TABLE(p_schema, '$.VIEW_LIST[*]' COLUMNS (n VARCHAR(64) PATH '$.view_name', d LONGTEXT PATH '$.view_definition', k VARCHAR(10) PATH '$.check_option', s VARCHAR(10) PATH '$.security_type')) AS j ORDER BY j.n;
  IF v_pre <> '' THEN     -- 뷰가 쓰는 함수도 대상 DB 의 것으로 (이름만 있으면 지금 DB 의 함수가 된다)
    SELECT MIN(m.object_name) INTO v_fn FROM tmp_model_statement AS m WHERE m.object_type = 'FUNCTION';
    WHILE v_fn IS NOT NULL DO
      SET v_fn1 = CONCAT(ufn_quote_name(v_fn), '('), v_fn2 = CONCAT(v_pre, ufn_quote_name(v_fn), '(');
      UPDATE tmp_model_statement SET statement = REPLACE(REPLACE(statement, v_fn2, v_fn1), v_fn1, v_fn2) WHERE object_type = 'VIEW';
      SELECT MIN(m.object_name) INTO v_fn FROM tmp_model_statement AS m WHERE m.object_type = 'FUNCTION' AND m.object_name > v_fn;
    END WHILE;
  END IF;

  INSERT INTO tmp_model_statement (phase, object_type, object_name, statement)
  SELECT 70, 'FOREIGN_KEY', j.n, CONCAT('ALTER TABLE ', v_pre, ufn_quote_name(j.t), ' ADD CONSTRAINT ', ufn_quote_name(j.n), ' ', REPLACE(j.d, '`{db}`.', v_pre))
  FROM   JSON_TABLE(p_schema, '$.FOREIGN_KEY_LIST[*]' COLUMNS (t VARCHAR(64) PATH '$.table_name', n VARCHAR(64) PATH '$.fk_name', d LONGTEXT PATH '$.fk_definition')) AS j ORDER BY j.t, j.n;
  INSERT INTO tmp_model_statement (phase, object_type, object_name, statement)
  SELECT 80, 'CHECK_CONSTRAINT', k.name, CONCAT('ALTER TABLE ', v_pre, ufn_quote_name(k.table_name), ' ADD CONSTRAINT ', ufn_quote_name(k.name), ' CHECK (', k.definition, ')', IF(COALESCE(k.is_disabled, 0), ' NOT ENFORCED', ''))
  FROM   tmp_model_check AS k WHERE COALESCE(k.lvl, '') <> 'Column' ORDER BY k.table_name, k.name;
  INSERT INTO tmp_model_statement (phase, object_type, object_name, statement, sql_mode)
  SELECT 85, 'PROCEDURE', j.n, CONCAT('CREATE PROCEDURE ', v_pre, ufn_quote_name(j.n), '(', j.a, ')', IF(j.dt, ' DETERMINISTIC', ' NOT DETERMINISTIC'), ' ', j.da, ' SQL SECURITY ', j.s, ' COMMENT ', QUOTE(COALESCE(j.c, '')), '\n', j.d), j.m
  FROM   JSON_TABLE(p_schema, '$.PROCEDURE_LIST[*]' COLUMNS (n VARCHAR(64) PATH '$.procedure_name', a LONGTEXT PATH '$.arguments', dt INT PATH '$.is_deterministic', da VARCHAR(30) PATH '$.data_access', s VARCHAR(10) PATH '$.security_type', c TEXT PATH '$.comment', d LONGTEXT PATH '$.definition', m TEXT PATH '$.sql_mode')) AS j ORDER BY j.n;
  INSERT INTO tmp_model_statement (phase, object_type, object_name, statement, sql_mode)
  SELECT 90, 'TRIGGER', j.n, CONCAT('CREATE TRIGGER ', v_pre, ufn_quote_name(j.n), ' ', j.tm, ' ', j.e, ' ON ', v_pre, ufn_quote_name(j.t), ' FOR EACH ROW ', j.d), j.m
  FROM   JSON_TABLE(p_schema, '$.TRIGGER_LIST[*]' COLUMNS (o FOR ORDINALITY, t VARCHAR(64) PATH '$.parent_name', n VARCHAR(64) PATH '$.trigger_name', tm VARCHAR(10) PATH '$.timing', e VARCHAR(10) PATH '$.event', d LONGTEXT PATH '$.definition', m TEXT PATH '$.sql_mode')) AS j ORDER BY j.o;
  INSERT INTO tmp_model_statement (phase, object_type, object_name, statement, sql_mode)
  SELECT 97, 'EVENT', j.n, CONCAT('CREATE EVENT ', v_pre, ufn_quote_name(j.n), ' ON SCHEDULE ', j.sc, ' ON COMPLETION ', j.oc, IF(j.x, ' DISABLE', ' ENABLE'), ' COMMENT ', QUOTE(COALESCE(j.c, '')), ' DO ', j.d), j.m
  FROM   JSON_TABLE(p_schema, '$.EVENT_LIST[*]' COLUMNS (n VARCHAR(64) PATH '$.event_name', sc TEXT PATH '$.schedule', oc VARCHAR(20) PATH '$.on_completion', x INT PATH '$.is_disabled', c TEXT PATH '$.comment', d LONGTEXT PATH '$.definition', m TEXT PATH '$.sql_mode')) AS j ORDER BY j.n;
  UPDATE tmp_model_statement
  SET    message = '본문의 역슬래시가 풀려 있을 수 있다. 원본의 SHOW CREATE TRIGGER 로 만든다', status = IF(p_target_catalog_name IS NULL, status, 'MANUAL')
  WHERE  phase = 90 AND LOCATE('\\', statement) > 0;

  IF p_target_catalog_name IS NOT NULL THEN
    UPDATE tmp_model_statement SET status = 'PENDING' WHERE status = 'SCRIPT';
    WHILE v_done > 0 DO
      SET v_done = 0;
      SELECT MIN(m.id) INTO v_id FROM tmp_model_statement AS m WHERE m.status IN ('PENDING', 'FAILED');
      WHILE v_id IS NOT NULL DO
        SELECT m.statement, m.sql_mode INTO @neo_model_sql, v_mode FROM tmp_model_statement AS m WHERE m.id = v_id;
        SET v_msg = NULL;
        BEGIN
          DECLARE EXIT HANDLER FOR SQLEXCEPTION GET DIAGNOSTICS CONDITION 1 v_msg = MESSAGE_TEXT;
          IF v_mode IS NOT NULL THEN
            SET SESSION sql_mode = v_mode;
          END IF;
          PREPARE neo_model_stmt FROM @neo_model_sql;
          EXECUTE neo_model_stmt;
          DEALLOCATE PREPARE neo_model_stmt;
        END;
        SET SESSION sql_mode = v_old;
        IF v_msg IS NULL THEN
          SET v_done = v_done + 1, v_order = v_order + 1;
          UPDATE tmp_model_statement SET status = 'DONE', exec_order = v_order, message = NULL WHERE id = v_id;
        ELSE
          UPDATE tmp_model_statement SET status = 'FAILED', message = v_msg WHERE id = v_id;
        END IF;
        SELECT MIN(m.id) INTO v_id FROM tmp_model_statement AS m WHERE m.status IN ('PENDING', 'FAILED') AND m.id > v_id;
      END WHILE;
    END WHILE;
    SET @neo_model_sql = NULL;
  END IF;

  SET SESSION group_concat_max_len = v_gcm;
  SELECT ROW_NUMBER() OVER (ORDER BY m.exec_order IS NULL, m.exec_order, m.id) AS seq, m.phase, m.object_type, m.object_name, m.statement, m.status, m.message FROM tmp_model_statement AS m ORDER BY 1;
END//
DELIMITER ;
