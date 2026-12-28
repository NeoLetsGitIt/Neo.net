-- [Model] DB 하나의 개체 명세를 종류별 JSON 배열로   (SQL Server: dbo.uspGetSchemaObjectByType)
--   p_object_type : 1 TABLE 2 TABLE_COLUMN 3 INDEX 4 INDEX_COLUMN 7 PROCEDURE 8 FUNCTION 9 SEQUENCE 10 TRIGGER 13 VIEW 14 FOREIGN_KEY 15 CHECK_CONSTRAINT 18 EVENT (그 밖의 1~17 은 빈 배열)
--   같은 DB 의 이름은 `{db}`. 로 적는다 (이름이 다른 DB 끼리도 비교하고 만들 수 있게). DEFINER 와 AUTO_INCREMENT 의 현재 값은 담지 않는다.
--   공간 컬럼의 SRID, FULLTEXT 의 파서는 담지 않는다.
--   프로시저 · 함수 · 트리거 · 이벤트의 본문은 information_schema 가 문자열 안의 따옴표와 역슬래시를 풀어서 돌려준다.
--   비교에는 쓸 수 있지만 그대로 다시 만들 수 없을 수 있다. 원문은 SHOW CREATE ... 나 mysqldump 로 얻는다.
--   예: CALL usp_get_schema_object_by_type(NULL, 1, @json); SELECT @json;   오류: CF003 없는 DB, CF005 없는 종류 번호
DROP PROCEDURE IF EXISTS usp_get_schema_object_by_type;

DELIMITER //
CREATE PROCEDURE usp_get_schema_object_by_type(
  IN  p_catalog_name  VARCHAR(64),      -- NULL = 이 DB
  IN  p_object_type   INT,
  OUT p_json          LONGTEXT
)
BEGIN
  DECLARE v_db    VARCHAR(64) DEFAULT COALESCE(p_catalog_name, DATABASE());
  DECLARE v_q     VARCHAR(200) DEFAULT CONCAT(ufn_quote_name(v_db), '.');
  DECLARE v_json  LONGTEXT;
  DECLARE v_msg   VARCHAR(128);
  DECLARE v_gcm   BIGINT UNSIGNED DEFAULT @@session.group_concat_max_len;

  DECLARE EXIT HANDLER FOR SQLEXCEPTION
  BEGIN
    SET SESSION group_concat_max_len = v_gcm;
    RESIGNAL;
  END;

  IF ufn_schema_object_type(p_object_type) IS NULL THEN
    SET v_msg = CONCAT('없는 개체 종류 번호입니다 (1~18): ', COALESCE(p_object_type, 'NULL'));
    SIGNAL SQLSTATE 'CF005' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50005;
  ELSEIF NOT EXISTS (SELECT 1 FROM information_schema.SCHEMATA AS s WHERE s.SCHEMA_NAME = v_db) THEN
    SET v_msg = LEFT(CONCAT('없는 DB 입니다: ', v_db), 128);
    SIGNAL SQLSTATE 'CF003' SET MESSAGE_TEXT = v_msg, MYSQL_ERRNO = 50003;
  END IF;
  SET SESSION group_concat_max_len = 1073741824;

  IF p_object_type = 1 THEN
    SELECT GROUP_CONCAT(JSON_OBJECT('table_name', t.TABLE_NAME, 'engine', t.ENGINE, 'collation_name', t.TABLE_COLLATION, 'options', TRIM(REPLACE(t.CREATE_OPTIONS, 'partitioned', '')),
                                    'partition_definition', p.def, 'comment', t.TABLE_COMMENT) ORDER BY t.TABLE_NAME SEPARATOR ',\n')
    INTO   v_json
    FROM   information_schema.TABLES AS t
    LEFT   JOIN (SELECT x.TABLE_NAME AS name,
                        CONCAT('PARTITION BY ', MAX(x.PARTITION_METHOD), ' (', COALESCE(MAX(x.PARTITION_EXPRESSION), ''), ')',
                               COALESCE(CONCAT(' SUBPARTITION BY ', MAX(x.SUBPARTITION_METHOD), ' (', COALESCE(MAX(x.SUBPARTITION_EXPRESSION), ''), ') SUBPARTITIONS ', MAX(x.SUBPARTITION_ORDINAL_POSITION)), ''),
                               IF(MAX(x.PARTITION_METHOD) LIKE 'RANGE%' OR MAX(x.PARTITION_METHOD) LIKE 'LIST%',
                                  CONCAT(' (', GROUP_CONCAT(IF(COALESCE(x.SUBPARTITION_ORDINAL_POSITION, 1) = 1,
                                                               CONCAT('PARTITION ', ufn_quote_name(x.PARTITION_NAME), IF(x.PARTITION_METHOD LIKE 'RANGE%', ' VALUES LESS THAN (', ' VALUES IN ('), x.PARTITION_DESCRIPTION, ')'), NULL)
                                                            ORDER BY x.PARTITION_ORDINAL_POSITION SEPARATOR ', '), ')'),
                                  CONCAT(' PARTITIONS ', MAX(x.PARTITION_ORDINAL_POSITION)))) AS def
                 FROM   information_schema.PARTITIONS AS x WHERE x.TABLE_SCHEMA = v_db AND x.PARTITION_NAME IS NOT NULL GROUP BY x.TABLE_NAME) AS p ON p.name = t.TABLE_NAME
    WHERE  t.TABLE_SCHEMA = v_db AND t.TABLE_TYPE IN ('BASE TABLE', 'SYSTEM VERSIONED');
  ELSEIF p_object_type = 2 THEN
    SELECT GROUP_CONCAT(JSON_OBJECT('table_name', c.TABLE_NAME, 'column_id', c.ORDINAL_POSITION, 'col_name', c.COLUMN_NAME, 'col_type', c.COLUMN_TYPE, 'is_nullable', c.IS_NULLABLE = 'YES',
                                    'is_identity', c.EXTRA LIKE '%auto_increment%', 'collation_name', c.COLLATION_NAME, 'is_computed', COALESCE(c.GENERATION_EXPRESSION, '') <> '',
                                    'is_persisted', c.EXTRA LIKE '%STORED GENERATED%',
                                    'computed_definition', NULLIF(ufn_schema_unescape(c.GENERATION_EXPRESSION), ''),
                                    'default_definition', CASE WHEN c.COLUMN_DEFAULT IS NULL THEN NULL
                                                               WHEN c.EXTRA LIKE '%DEFAULT_GENERATED%' THEN IF(c.COLUMN_DEFAULT LIKE 'CURRENT_TIMESTAMP%', c.COLUMN_DEFAULT, CONCAT('(', ufn_schema_unescape(c.COLUMN_DEFAULT), ')'))
                                                               WHEN c.DATA_TYPE IN ('bit', 'binary', 'varbinary') THEN c.COLUMN_DEFAULT
                                                               ELSE QUOTE(c.COLUMN_DEFAULT) END,
                                    'on_update', NULLIF(REGEXP_SUBSTR(c.EXTRA, '(?i)on update [^ ]+'), ''), 'is_invisible', c.EXTRA LIKE '%INVISIBLE%', 'comment', c.COLUMN_COMMENT)
                        ORDER BY c.TABLE_NAME, c.ORDINAL_POSITION SEPARATOR ',\n')
    INTO   v_json
    FROM   information_schema.COLUMNS AS c
    JOIN  (SELECT t.TABLE_NAME AS name FROM information_schema.TABLES AS t WHERE t.TABLE_SCHEMA = v_db AND t.TABLE_TYPE IN ('BASE TABLE', 'SYSTEM VERSIONED') GROUP BY t.TABLE_NAME) AS b ON b.name = c.TABLE_NAME
    WHERE  c.TABLE_SCHEMA = v_db;
  ELSEIF p_object_type = 3 THEN
    SELECT GROUP_CONCAT(JSON_OBJECT('table_name', i.tbl, 'index_name', i.idx, 'type_desc', i.tp, 'is_unique', i.uq, 'is_primary_key', i.idx = 'PRIMARY', 'key_definition', i.def, 'is_disabled', i.inv, 'comment', i.cmt)
                        ORDER BY i.tbl, i.idx <> 'PRIMARY', i.idx SEPARATOR ',\n')
    INTO   v_json
    FROM  (SELECT s.TABLE_NAME AS tbl, s.INDEX_NAME AS idx, MAX(s.INDEX_TYPE) AS tp, MAX(s.NON_UNIQUE) = 0 AS uq, MAX(s.INDEX_COMMENT) AS cmt,
                  MAX(s.IS_VISIBLE) = 'NO' AS inv,
                  GROUP_CONCAT(IF(s.COLUMN_NAME IS NULL, CONCAT('(', ufn_schema_unescape(s.EXPRESSION), ')'), CONCAT(ufn_quote_name(s.COLUMN_NAME), IF(s.INDEX_TYPE = 'SPATIAL', '', COALESCE(CONCAT('(', s.SUB_PART, ')'), '')))),
                               IF(s.COLLATION = 'D', ' DESC', '') ORDER BY s.SEQ_IN_INDEX SEPARATOR ', ') AS def
           FROM   information_schema.STATISTICS AS s WHERE s.TABLE_SCHEMA = v_db GROUP BY s.TABLE_NAME, s.INDEX_NAME) AS i;
  ELSEIF p_object_type = 4 THEN
    SELECT GROUP_CONCAT(JSON_OBJECT('table_name', s.TABLE_NAME, 'index_name', s.INDEX_NAME, 'index_column_id', s.SEQ_IN_INDEX,
                                    'column_name', COALESCE(s.COLUMN_NAME, ufn_schema_unescape(s.EXPRESSION)),
                                    'prefix_length', s.SUB_PART, 'is_descending_key', COALESCE(s.COLLATION = 'D', 0)) ORDER BY s.TABLE_NAME, s.INDEX_NAME, s.SEQ_IN_INDEX SEPARATOR ',\n')
    INTO   v_json FROM information_schema.STATISTICS AS s WHERE s.TABLE_SCHEMA = v_db;
  ELSEIF p_object_type IN (7, 8) THEN
    SELECT GROUP_CONCAT(JSON_OBJECT(IF(p_object_type = 7, 'procedure_name', 'function_name'), r.ROUTINE_NAME, 'arguments', COALESCE(a.args, ''),
                                    'returns', IF(p_object_type = 7, NULL, CONCAT(r.DTD_IDENTIFIER, COALESCE(CONCAT(' CHARSET ', r.CHARACTER_SET_NAME, ' COLLATE ', r.COLLATION_NAME), ''))),
                                    'definition', r.ROUTINE_DEFINITION, 'is_deterministic', r.IS_DETERMINISTIC = 'YES', 'data_access', r.SQL_DATA_ACCESS, 'security_type', r.SECURITY_TYPE, 'sql_mode', r.SQL_MODE, 'comment', r.ROUTINE_COMMENT)
                        ORDER BY r.ROUTINE_NAME SEPARATOR ',\n')
    INTO   v_json
    FROM   information_schema.ROUTINES AS r
    LEFT   JOIN (SELECT p.SPECIFIC_NAME AS name, GROUP_CONCAT(IF(p_object_type = 7, CONCAT(p.PARAMETER_MODE, ' '), ''), ufn_quote_name(p.PARAMETER_NAME), ' ', p.DTD_IDENTIFIER,
                                                              COALESCE(CONCAT(' CHARSET ', p.CHARACTER_SET_NAME, ' COLLATE ', p.COLLATION_NAME), '') ORDER BY p.ORDINAL_POSITION SEPARATOR ', ') AS args
                 FROM   information_schema.PARAMETERS AS p WHERE p.SPECIFIC_SCHEMA = v_db AND p.ORDINAL_POSITION > 0 AND p.ROUTINE_TYPE = IF(p_object_type = 7, 'PROCEDURE', 'FUNCTION') GROUP BY p.SPECIFIC_NAME) AS a ON a.name = r.ROUTINE_NAME
    WHERE  r.ROUTINE_SCHEMA = v_db AND r.ROUTINE_TYPE = IF(p_object_type = 7, 'PROCEDURE', 'FUNCTION');
  ELSEIF p_object_type = 10 THEN
    SELECT GROUP_CONCAT(JSON_OBJECT('parent_name', g.EVENT_OBJECT_TABLE, 'trigger_name', g.TRIGGER_NAME, 'timing', g.ACTION_TIMING, 'event', g.EVENT_MANIPULATION, 'action_order', g.ACTION_ORDER, 'definition', g.ACTION_STATEMENT, 'sql_mode', g.SQL_MODE)
                        ORDER BY g.EVENT_OBJECT_TABLE, g.ACTION_TIMING, g.EVENT_MANIPULATION, g.ACTION_ORDER SEPARATOR ',\n')
    INTO   v_json FROM information_schema.TRIGGERS AS g WHERE g.TRIGGER_SCHEMA = v_db;
  ELSEIF p_object_type = 13 THEN
    SELECT GROUP_CONCAT(JSON_OBJECT('view_name', v.TABLE_NAME,     -- 함수 이름은 만든 방법에 따라 DB 가 붙기도 빠지기도 해서 뺀다
                                    'view_definition', REGEXP_REPLACE(REPLACE(v.VIEW_DEFINITION, v_q, '`{db}`.'), '`[{]db[}]`[.](`[^`]+`[(])', '$1'),
                                    'check_option', v.CHECK_OPTION, 'security_type', v.SECURITY_TYPE) ORDER BY v.TABLE_NAME SEPARATOR ',\n')
    INTO   v_json FROM information_schema.VIEWS AS v WHERE v.TABLE_SCHEMA = v_db;
  ELSEIF p_object_type = 14 THEN
    SELECT GROUP_CONCAT(JSON_OBJECT('table_name', k.tbl, 'fk_name', k.fk, 'ref_table_name', k.ref, 'fk_definition',
                                    CONCAT('FOREIGN KEY (', k.cols, ') REFERENCES ', IF(k.ref_db = v_db, '`{db}`', ufn_quote_name(k.ref_db)), '.', ufn_quote_name(k.ref), ' (', k.ref_cols, ') ON DELETE ', r.del, ' ON UPDATE ', r.upd))
                        ORDER BY k.tbl, k.fk SEPARATOR ',\n')
    INTO   v_json
    FROM  (SELECT u.TABLE_NAME AS tbl, u.CONSTRAINT_NAME AS fk, MAX(u.REFERENCED_TABLE_SCHEMA) AS ref_db, MAX(u.REFERENCED_TABLE_NAME) AS ref,
                  GROUP_CONCAT(ufn_quote_name(u.COLUMN_NAME) ORDER BY u.ORDINAL_POSITION SEPARATOR ', ') AS cols, GROUP_CONCAT(ufn_quote_name(u.REFERENCED_COLUMN_NAME) ORDER BY u.ORDINAL_POSITION SEPARATOR ', ') AS ref_cols
           FROM   information_schema.KEY_COLUMN_USAGE AS u WHERE u.TABLE_SCHEMA = v_db AND u.REFERENCED_TABLE_NAME IS NOT NULL GROUP BY u.TABLE_NAME, u.CONSTRAINT_NAME) AS k
    JOIN  (SELECT c.TABLE_NAME AS tbl, c.CONSTRAINT_NAME AS fk, MAX(c.DELETE_RULE) AS del, MAX(c.UPDATE_RULE) AS upd
           FROM   information_schema.REFERENTIAL_CONSTRAINTS AS c WHERE c.CONSTRAINT_SCHEMA = v_db GROUP BY c.TABLE_NAME, c.CONSTRAINT_NAME) AS r ON r.tbl = k.tbl AND r.fk = k.fk;
  ELSEIF p_object_type = 15 THEN
    SELECT GROUP_CONCAT(JSON_OBJECT('table_name', t.TABLE_NAME, 'constraint_name', c.CONSTRAINT_NAME, 'check_definition', ufn_schema_unescape(c.CHECK_CLAUSE), 'is_disabled', t.ENFORCED = 'NO') ORDER BY t.TABLE_NAME, c.CONSTRAINT_NAME SEPARATOR ',\n')
    INTO   v_json
    FROM   information_schema.CHECK_CONSTRAINTS AS c
    JOIN   information_schema.TABLE_CONSTRAINTS AS t ON t.CONSTRAINT_SCHEMA = c.CONSTRAINT_SCHEMA AND t.CONSTRAINT_NAME = c.CONSTRAINT_NAME AND t.CONSTRAINT_TYPE = 'CHECK'
    WHERE  c.CONSTRAINT_SCHEMA = v_db;
  ELSEIF p_object_type = 18 THEN
    SELECT GROUP_CONCAT(JSON_OBJECT('event_name', e.EVENT_NAME, 'schedule', IF(e.EVENT_TYPE = 'ONE TIME', CONCAT('AT ', QUOTE(CAST(e.EXECUTE_AT AS CHAR))),
                                      CONCAT('EVERY ', IF(e.INTERVAL_VALUE REGEXP '^[0-9]+$', e.INTERVAL_VALUE, QUOTE(TRIM(BOTH '''' FROM e.INTERVAL_VALUE))), ' ', e.INTERVAL_FIELD, IF(e.STARTS IS NULL, '', CONCAT(' STARTS ', QUOTE(CAST(e.STARTS AS CHAR)))), IF(e.ENDS IS NULL, '', CONCAT(' ENDS ', QUOTE(CAST(e.ENDS AS CHAR)))))),
                                    'on_completion', e.ON_COMPLETION, 'is_disabled', e.STATUS <> 'ENABLED', 'time_zone', e.TIME_ZONE,
                                    'definition', e.EVENT_DEFINITION,
                                    'sql_mode', e.SQL_MODE, 'comment', e.EVENT_COMMENT) ORDER BY e.EVENT_NAME SEPARATOR ',\n')
    INTO   v_json FROM information_schema.EVENTS AS e WHERE e.EVENT_SCHEMA = v_db;
  END IF;

  SET SESSION group_concat_max_len = v_gcm;
  SET p_json = CONCAT('[', COALESCE(v_json, ''), ']');
END//

DELIMITER ;