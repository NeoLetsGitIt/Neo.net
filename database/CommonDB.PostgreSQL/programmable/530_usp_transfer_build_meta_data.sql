-- [Transfer] 규칙으로 이전 쿼리를 만들어 transfer_meta_data 에 저장 (rule_set 통째로 교체)   (SQL Server: dbo.uspTransferBuildMetaData)
--   1) usp_transfer_check_rule 로 규칙을 검사한다. 문제가 있으면 status = 'RULE_ISSUE' 행들을 돌려주고 저장하지 않는다.
--   2) 규칙마다 export / reffer / import / clean 쿼리를 만든다. 컬럼은 생성(GENERATED) 컬럼을 뺀 전부.
--        IDENTITY · serial 컬럼: 다른 규칙이 참조하지 않는 INSERT-* 테이블은 그 컬럼을 빼고 넣어 대상에서 새 값을 받는다.
--                                참조되는 테이블이나 MERGE 는 값을 지켜야 하므로 OVERRIDING SYSTEM VALUE 로 넣는다 (시퀀스는 import 가 맞춘다).
--        MERGE 의 SUM 은 숫자면 더하고(NULL = 0), 날짜면 원본의 남은 시간(원본 - 지금, 0 이상)을 대상에 더한다.
--   3) 만든 쿼리를 빈 범위로 실제 실행하고 되돌려 오류를 잡는다. 실패하면 'BUILD_ERROR' 행들을 돌려주고 저장하지 않는다.
--   p_debug = true 면 만든 쿼리를 'DEBUG' 행으로 보여주고 저장하지 않는다.  성공은 'BUILT' 한 행.
--   쿼리 인자: $1 owner_key bigint, $2 new_owner_key bigint, $3 options json, $4 json_data json
--   오류: CF003 규칙 없음
CREATE OR REPLACE FUNCTION usp_transfer_build_meta_data(
  p_rule_set        text,
  p_check_unlisted  boolean DEFAULT true,
  p_debug           boolean DEFAULT false
)
RETURNS TABLE (status text, issue_type text, schema_name text, table_name text, execute_type text, query_name text, detail text, query text)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  r           record;
  q           record;
  v_obj       text;
  v_where     text;
  v_cols      text;
  v_cols_new  text;
  v_sel       text;
  v_ins       text;
  v_upd       text;
  v_on        text;
  v_pk1       text;
  v_source    text;
  v_identity  boolean;
  v_over      text;
  v_export    text;
  v_reffer    text;
  v_import    text;
  v_check     text;
  v_clean     text;
  v_cleanchk  text;
  v_failed    boolean := false;
BEGIN
  RETURN QUERY SELECT 'RULE_ISSUE', c.issue_type, c.schema_name, c.table_name, c.execute_type, NULL::text, c.detail, NULL::text
               FROM usp_transfer_check_rule(p_rule_set, p_check_unlisted) AS c;
  IF FOUND THEN
    RETURN;
  END IF;

  PERFORM usp_transfer_load_keys(NULL);
  CREATE TEMP TABLE IF NOT EXISTS tmp_transfer_meta (LIKE transfer_meta_data INCLUDING DEFAULTS) ON COMMIT DELETE ROWS;
  DELETE FROM tmp_transfer_meta;

  FOR r IN
    SELECT row_number() OVER (ORDER BY t.lvl, t.data_key, t.key_column, t.execute_type) AS idx, t.*, g.data_key AS reffer_key,
           EXISTS (SELECT 1 FROM tmp_transfer_rule AS x JOIN tmp_transfer_rule AS y ON y.rule_id = x.reffer_rule_id WHERE y.data_key = t.data_key) AS is_reffered
    FROM   tmp_transfer_rule AS t
    LEFT   JOIN tmp_transfer_rule AS g ON g.rule_id = t.reffer_rule_id
    WHERE  t.execute_type <> 'EXCLUDE'
    ORDER  BY 1
  LOOP
    v_obj := format('%I.%I', r.schema_name, r.table_name);
    v_export := NULL; v_reffer := NULL; v_import := NULL; v_check := NULL; v_clean := NULL; v_cleanchk := NULL;

    -- 범위 조건
    v_where := format(' WHERE %I ', r.key_column)
            || CASE WHEN r.execute_type IN ('INSERT-BY-KEY', 'DELETE') THEN 'IN (SELECT key_value FROM tmp_transfer_key)'
                    WHEN r.execute_type = 'INSERT-BY-REFERRING' THEN format('IN (SELECT key_value FROM tmp_transfer_ref_key WHERE table_name = %L)', r.reffer_key)
                    ELSE '= $1' END
            || coalesce(' AND (' || r.where_and || ')', '');

    -- 컬럼
    SELECT string_agg(format('%I', c.column_name), ', ' ORDER BY c.column_id),
           string_agg(format('%I', c.column_name), ', ' ORDER BY c.column_id) FILTER (WHERE NOT c.is_identity),
           string_agg(CASE WHEN rp.expression IS NOT NULL THEN format('(%s)::%s AS %I', rp.expression, c.type_text, c.column_name)
                           WHEN c.column_name = r.owner_column THEN format('coalesce($2, %1$I)::%2$s AS %1$I', c.column_name, c.type_text)
                           ELSE format('%I', c.column_name) END, ', ' ORDER BY c.column_id),
           string_agg(format('source.%I', c.column_name), ', ' ORDER BY c.column_id),
           string_agg(format('%I = ', c.column_name)
                      || CASE upper(mf.expression)
                           WHEN 'SUM' THEN CASE WHEN c.type_name IN ('timestamp', 'timestamptz', 'date')
                             THEN format('(CASE WHEN source.%1$I > now() THEN coalesce(target.%1$I, now()) + (source.%1$I - now()) ELSE target.%1$I END)::%2$s', c.column_name, c.type_text)
                             ELSE format('coalesce(target.%1$I, ''0'') + coalesce(source.%1$I, ''0'')', c.column_name) END
                           WHEN 'LEAST' THEN format('least(target.%1$I, source.%1$I)', c.column_name)
                           WHEN 'GREATEST' THEN format('greatest(target.%1$I, source.%1$I)', c.column_name)
                           ELSE format('source.%I', c.column_name) END, ', ' ORDER BY c.column_id) FILTER (WHERE c.pk_ordinal IS NULL AND NOT c.is_identity),
           string_agg(format('target.%1$I = source.%1$I', c.column_name), ' AND ' ORDER BY c.pk_ordinal) FILTER (WHERE c.pk_ordinal IS NOT NULL),
           min(c.column_name) FILTER (WHERE c.pk_ordinal = 1),
           bool_or(c.is_identity)
    INTO   v_cols, v_cols_new, v_sel, v_ins, v_upd, v_on, v_pk1, v_identity
    FROM   tmp_transfer_column AS c
    LEFT   JOIN LATERAL (SELECT l.expression FROM ufn_transfer_split_list(r.replace_list) AS l WHERE l.is_valid AND l.column_name = c.column_name ORDER BY l.ordinal LIMIT 1) AS rp ON true
    LEFT   JOIN LATERAL (SELECT l.expression FROM ufn_transfer_split_list(r.merge_list) AS l WHERE l.is_valid AND l.column_name = c.column_name ORDER BY l.ordinal LIMIT 1) AS mf ON true
    WHERE  c.schema_name = r.schema_name AND c.table_name = r.table_name AND NOT c.is_computed;

    v_source := format('SELECT %s FROM json_populate_recordset(NULL::%s, $4)', v_sel, v_obj);
    v_over := CASE WHEN v_identity THEN 'OVERRIDING SYSTEM VALUE ' ELSE '' END;

    IF r.execute_type <> 'DELETE' THEN
      v_export := format('SELECT json_agg(row_to_json(x)) FROM (SELECT %s FROM %s%s) AS x', v_cols, v_obj, v_where);
      v_check := format('SELECT count(*) FROM (%s) AS x', v_source);

      IF r.execute_type <> 'MERGE' AND v_identity AND NOT r.is_reffered AND v_cols_new IS NOT NULL THEN
        v_import := format('INSERT INTO %s (%s) SELECT %s FROM (%s) AS x', v_obj, v_cols_new, v_cols_new, v_source);
      ELSIF r.execute_type IN ('INSERT-BY-KEY', 'INSERT-BY-OWNER') THEN
        v_import := format('INSERT INTO %s (%s) %s%s', v_obj, v_cols, v_over, v_source);
      ELSE
        v_import := format('MERGE INTO %s AS target USING (%s) AS source ON %s WHEN NOT MATCHED THEN INSERT (%s) %sVALUES (%s)',
                           v_obj, v_source, CASE WHEN r.execute_type = 'MERGE' THEN coalesce('(' || r.merge_on || ')', v_on) ELSE v_on END, v_cols, v_over, v_ins)
                    || coalesce(' WHEN MATCHED THEN UPDATE SET ' || v_upd, '');
      END IF;
    END IF;

    -- 참조되는 테이블: 첫 PK 값을 모은다
    IF r.is_reffered THEN
      v_reffer := format('INSERT INTO tmp_transfer_ref_key (table_name, key_value) SELECT DISTINCT %L, %I::bigint FROM %s%s ON CONFLICT DO NOTHING', r.data_key, v_pk1, v_obj, v_where);
    END IF;

    -- 원본 정리
    IF r.execute_type <> 'MERGE' OR upper(r.init_list) = 'DELETE' THEN
      v_clean := format('DELETE FROM %s%s', v_obj, v_where);
    ELSIF r.init_list IS NOT NULL THEN
      SELECT format('UPDATE %s SET %s%s', v_obj, string_agg(format('%I = %s', l.column_name, l.expression), ', ' ORDER BY l.ordinal), v_where)
      INTO   v_clean FROM ufn_transfer_split_list(r.init_list) AS l WHERE l.is_valid;
    END IF;
    IF v_clean IS NOT NULL THEN
      v_cleanchk := format('SELECT count(*) FROM %s%s', v_obj, v_where);
    END IF;

    INSERT INTO tmp_transfer_meta (rule_set, process_idx, schema_name, table_name, data_key, execute_type, key_column, reffer_table, process_level,
                                   query_export, query_reffer, query_import, query_import_check, query_clean, query_clean_check)
    SELECT p_rule_set, r.idx, r.schema_name, r.table_name, r.data_key, r.execute_type, r.key_column, r.reffer_key, r.lvl, a.q[1], a.q[2], a.q[3], a.q[4], a.q[5], a.q[6]
    FROM  (SELECT array_agg(regexp_replace(regexp_replace(regexp_replace(u.v, '@NewOwnerKey\M', '$2', 'gi'), '@OwnerKey\M', '$1', 'gi'), '@Options\M', '$3', 'gi') ORDER BY u.no) AS q
           FROM   unnest(ARRAY[v_export, v_reffer, v_import, v_check, v_clean, v_cleanchk]) WITH ORDINALITY AS u(v, no)) AS a;
  END LOOP;

  -- 빈 범위로 실행해서 검증 (쓰기는 되돌린다)
  FOR q IN
    SELECT m.process_idx, m.schema_name, m.table_name, m.execute_type, v.name, v.query
    FROM   tmp_transfer_meta AS m
    CROSS  JOIN LATERAL (VALUES (1, 'query_export', m.query_export), (2, 'query_reffer', m.query_reffer), (3, 'query_import_check', m.query_import_check),
                                (4, 'query_import', m.query_import), (5, 'query_clean_check', m.query_clean_check), (6, 'query_clean', m.query_clean)) AS v(no, name, query)
    WHERE  v.query IS NOT NULL
    ORDER  BY m.process_idx, v.no
  LOOP
    BEGIN
      EXECUTE q.query USING NULL::bigint, NULL::bigint, NULL::json, '[]'::json;
      RAISE EXCEPTION USING ERRCODE = 'CF000', MESSAGE = 'rollback';
    EXCEPTION
      WHEN SQLSTATE 'CF000' THEN
        NULL;
      WHEN OTHERS THEN
        v_failed := true;
        RETURN QUERY SELECT 'BUILD_ERROR', 'BUILD_ERROR', q.schema_name::text, q.table_name::text, q.execute_type::text, q.name, SQLSTATE || ' ' || SQLERRM, q.query;
    END;
  END LOOP;
  IF v_failed THEN
    RETURN;
  END IF;

  IF p_debug THEN
    RETURN QUERY
    SELECT 'DEBUG', NULL::text, m.schema_name::text, m.table_name::text, m.execute_type::text, v.name, format('process_idx %s / level %s', m.process_idx, m.process_level), v.query
    FROM   tmp_transfer_meta AS m
    CROSS  JOIN LATERAL (VALUES (1, 'query_export', m.query_export), (2, 'query_reffer', m.query_reffer), (3, 'query_import', m.query_import), (4, 'query_import_check', m.query_import_check),
                                (5, 'query_clean', m.query_clean), (6, 'query_clean_check', m.query_clean_check)) AS v(no, name, query)
    WHERE  v.query IS NOT NULL
    ORDER  BY m.process_idx, v.no;
    RETURN;
  END IF;

  DELETE FROM transfer_meta_data AS m WHERE m.rule_set = p_rule_set;
  INSERT INTO transfer_meta_data SELECT * FROM tmp_transfer_meta;

  RETURN QUERY
  SELECT 'BUILT', NULL::text, NULL::text, NULL::text, NULL::text, NULL::text,
         format('tables %s / export %s / reffer %s / import %s / clean %s / max level %s',
                count(*), count(m.query_export), count(m.query_reffer), count(m.query_import), count(m.query_clean), max(m.process_level)), NULL::text
  FROM   tmp_transfer_meta AS m;
END;
$$;