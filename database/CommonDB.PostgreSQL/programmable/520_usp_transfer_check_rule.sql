-- [Transfer] 이전 규칙 검사 (규칙 ↔ 이 DB 의 스키마)   (SQL Server: dbo.uspTransferCheckRule)
--   문제마다 한 행. 행이 없으면 문제 없음.
--     UNLISTED    : DB 에 있는데 규칙에 없는 테이블 (p_check_unlisted. 옮기지 않을 테이블은 EXCLUDE 로 등록. 프레임워크 표 config_* log_* transfer_* schema_versions 는 뺀다)
--     NO_TABLE    : 규칙에 있는데 DB 에 없는 테이블 (EXCLUDE 제외)
--     NO_COLUMN   : key / owner / replace / merge / init 에 쓴 컬럼이 없음
--     BAD_LIST    : 목록 속성 형식 오류, 알 수 없는 merge 함수, 분류에 맞지 않는 속성
--     BAD_REFFER  : reffer 대상 규칙이 없음 / 대상 테이블의 첫 PK 컬럼이 정수형이 아님
--     REFFER_LOOP : 참조가 순환함
--     NO_PK       : INSERT-BY-REFERRING / MERGE(merge_on 없음) 인데 PK 가 없음
--     BAD_TYPE    : 옮기면 뜻이 달라지는 컬럼 타입 (oid, regclass ...)
--   오류: CF003 규칙 없음
CREATE OR REPLACE FUNCTION usp_transfer_check_rule(
  p_rule_set        text,
  p_check_unlisted  boolean DEFAULT true
)
RETURNS TABLE (issue_type text, schema_name text, table_name text, execute_type text, detail text)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  PERFORM usp_transfer_load_rule(p_rule_set);

  RETURN QUERY
  WITH lists AS (
    SELECT r.rule_id, v.src, l.item, l.column_name, l.is_valid, upper(l.expression) AS func
    FROM   tmp_transfer_rule AS r
    CROSS  JOIN LATERAL (VALUES ('replace', r.replace_list), ('merge', r.merge_list), ('init', CASE WHEN upper(r.init_list) <> 'DELETE' THEN r.init_list END)) AS v(src, list)
    CROSS  JOIN LATERAL ufn_transfer_split_list(v.list) AS l
  ), cols AS (
    SELECT r.rule_id, v.src, v.col FROM tmp_transfer_rule AS r CROSS JOIN LATERAL (VALUES ('key', r.key_column), ('owner', r.owner_column)) AS v(src, col)
    WHERE  v.col IS NOT NULL AND r.execute_type <> 'EXCLUDE'
    UNION ALL
    SELECT l.rule_id, l.src, l.column_name FROM lists AS l WHERE l.is_valid
  ), issue(issue_type, schema_name, table_name, execute_type, detail) AS (
    SELECT DISTINCT 'UNLISTED', c.schema_name, c.table_name, NULL::text, '규칙에 없는 테이블 (옮기지 않으면 EXCLUDE 로 등록)'
    FROM   tmp_transfer_column AS c
    WHERE  p_check_unlisted AND NOT (c.schema_name = 'public' AND c.table_name ~ '^(config_|log_|transfer_|schema_versions$)')
    AND    NOT EXISTS (SELECT 1 FROM tmp_transfer_rule AS r WHERE r.schema_name = c.schema_name AND r.table_name = c.table_name)
    UNION ALL
    SELECT 'NO_TABLE', r.schema_name, r.table_name, r.execute_type, 'DB 에 없는 테이블: ' || current_database()
    FROM   tmp_transfer_rule AS r WHERE NOT r.has_table AND r.execute_type <> 'EXCLUDE'
    UNION ALL
    SELECT 'NO_COLUMN', r.schema_name, r.table_name, r.execute_type, x.src || ' 컬럼이 없음: ' || x.col
    FROM   cols AS x JOIN tmp_transfer_rule AS r ON r.rule_id = x.rule_id
    WHERE  r.has_table AND NOT EXISTS (SELECT 1 FROM tmp_transfer_column AS c WHERE c.schema_name = r.schema_name AND c.table_name = r.table_name AND c.column_name = x.col)
    UNION ALL
    SELECT 'BAD_LIST', r.schema_name, r.table_name, r.execute_type,
           x.src || CASE WHEN NOT x.is_valid THEN ' 항목 형식 오류 (col:식): ' ELSE ' 함수는 SUM / LEAST / GREATEST 만 가능: ' END || x.item
    FROM   lists AS x JOIN tmp_transfer_rule AS r ON r.rule_id = x.rule_id
    WHERE  NOT x.is_valid OR (x.src = 'merge' AND x.func NOT IN ('SUM', 'LEAST', 'GREATEST'))
    UNION ALL
    SELECT 'BAD_LIST', r.schema_name, r.table_name, r.execute_type, v.msg
    FROM   tmp_transfer_rule AS r
    CROSS  JOIN LATERAL (VALUES
             (r.execute_type <> 'MERGE' AND (r.merge_list IS NOT NULL OR r.merge_on IS NOT NULL OR r.init_list IS NOT NULL), 'merge / merge_on / init 은 MERGE 에서만 사용'),
             (r.execute_type <> 'INSERT-BY-REFERRING' AND r.reffer_to IS NOT NULL, 'reffer 는 INSERT-BY-REFERRING 에서만 사용'),
             (r.execute_type IN ('DELETE', 'EXCLUDE') AND (r.replace_list IS NOT NULL OR r.owner_column IS NOT NULL), 'replace / owner 는 옮기는 분류(INSERT-* / MERGE)에서만 사용')) AS v(bad, msg)
    WHERE  v.bad
    UNION ALL
    SELECT 'BAD_REFFER', r.schema_name, r.table_name, r.execute_type, 'reffer 대상 규칙이 없음 (EXCLUDE 제외): ' || r.reffer_to
    FROM   tmp_transfer_rule AS r WHERE r.execute_type = 'INSERT-BY-REFERRING' AND r.reffer_rule_id IS NULL
    UNION ALL
    SELECT DISTINCT 'BAD_REFFER', t.schema_name, t.table_name, t.execute_type,
           '참조되는 테이블의 첫 PK 컬럼이 없거나 정수형이 아님 (참조 키는 bigint): ' || coalesce(c.column_name || ' ' || c.type_name, 'PK 없음')
    FROM   tmp_transfer_rule AS r
    JOIN   tmp_transfer_rule AS t ON t.rule_id = r.reffer_rule_id AND t.has_table
    LEFT   JOIN tmp_transfer_column AS c ON c.schema_name = t.schema_name AND c.table_name = t.table_name AND c.pk_ordinal = 1
    WHERE  coalesce(c.type_name, '') NOT IN ('int8', 'int4', 'int2')
    UNION ALL
    SELECT 'REFFER_LOOP', r.schema_name, r.table_name, r.execute_type, '참조가 순환함: ' || r.reffer_to
    FROM   tmp_transfer_rule AS r WHERE r.lvl IS NULL AND r.reffer_rule_id IS NOT NULL
    UNION ALL
    SELECT 'NO_PK', r.schema_name, r.table_name, r.execute_type, 'PK 가 없어 MERGE 조건을 만들 수 없음' || CASE r.execute_type WHEN 'MERGE' THEN ' (merge_on 지정 필요)' ELSE '' END
    FROM   tmp_transfer_rule AS r
    WHERE  r.has_table AND (r.execute_type = 'INSERT-BY-REFERRING' OR (r.execute_type = 'MERGE' AND r.merge_on IS NULL))
    AND    NOT EXISTS (SELECT 1 FROM tmp_transfer_column AS c WHERE c.schema_name = r.schema_name AND c.table_name = r.table_name AND c.pk_ordinal IS NOT NULL)
    UNION ALL
    SELECT DISTINCT 'BAD_TYPE', r.schema_name, r.table_name, r.execute_type, '옮길 수 없는 컬럼 타입: ' || c.column_name || ' ' || c.type_name
    FROM   tmp_transfer_rule AS r JOIN tmp_transfer_column AS c ON c.schema_name = r.schema_name AND c.table_name = r.table_name
    WHERE  r.execute_type IN ('INSERT-BY-KEY', 'INSERT-BY-OWNER', 'INSERT-BY-REFERRING', 'MERGE') AND NOT c.is_supported AND NOT c.is_computed
  )
  SELECT i.* FROM issue AS i ORDER BY 1, 2, 3, 4, 5;
END;
$$;