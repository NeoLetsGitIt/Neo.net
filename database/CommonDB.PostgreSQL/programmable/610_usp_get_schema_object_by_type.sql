-- [Model] 이 DB 의 개체 명세를 종류별 JSON 배열로   (SQL Server: dbo.uspGetSchemaObjectByType)
--   확장이 만든 개체, 파티션이 부모에게서 물려받은 인덱스 · 제약 · 트리거, IDENTITY 가 쓰는 내부 시퀀스는 뺀다.
--   집계 함수와 C 함수는 다루지 않는다.   오류: CF005 없는 종류 번호 (1~17, ufn_schema_object_type 참고)
CREATE OR REPLACE FUNCTION usp_get_schema_object_by_type(p_object_type integer)
RETURNS json
LANGUAGE plpgsql
STABLE
AS $$
DECLARE
  v_json  json;
BEGIN
  IF p_object_type = 1 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, c.relname AS table_name,
             coalesce((SELECT k.conname FROM pg_constraint AS k WHERE k.conrelid = c.oid AND k.contype = 'p'), '') AS pk_name,
             c.relpersistence = 'u' AS is_unlogged, array_to_string(c.reloptions, ', ') AS options,
             pg_get_partkeydef(c.oid) AS partition_key,
             CASE WHEN c.relispartition THEN (SELECT i.inhparent::regclass::text FROM pg_inherits AS i WHERE i.inhrelid = c.oid) END AS partition_of,
             pg_get_expr(c.relpartbound, c.oid) AS partition_bound, obj_description(c.oid, 'pg_class') AS comment
      FROM   pg_class AS c JOIN pg_namespace AS n ON n.oid = c.relnamespace
      WHERE  c.relkind IN ('r', 'p') AND c.relpersistence <> 't' AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_class'::regclass AND e.objid = c.oid AND e.deptype = 'e')
      ORDER  BY 1, 2) AS q;
  ELSIF p_object_type = 2 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, c.relname AS table_name, a.attnum AS column_id, a.attname AS col_name, format_type(a.atttypid, a.atttypmod) AS col_type,
             NOT a.attnotnull AS is_nullable, a.attidentity <> '' AS is_identity, CASE a.attidentity WHEN 'a' THEN 'ALWAYS' WHEN 'd' THEN 'BY DEFAULT' END AS identity_generation,
             s.seqstart AS identity_seed, s.seqincrement AS identity_increment,
             CASE WHEN a.attcollation <> t.typcollation THEN format('%I.%I', l.nspname, o.collname) END AS collation_name,
             a.attgenerated <> '' AS is_computed, CASE WHEN a.attgenerated <> '' THEN pg_get_expr(d.adbin, d.adrelid) END AS computed_definition,
             CASE WHEN a.attgenerated = '' THEN pg_get_expr(d.adbin, d.adrelid) END AS default_definition, col_description(c.oid, a.attnum) AS comment
      FROM   pg_class AS c JOIN pg_namespace AS n ON n.oid = c.relnamespace
      JOIN   pg_attribute AS a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
      JOIN   pg_type AS t ON t.oid = a.atttypid
      LEFT   JOIN pg_attrdef AS d ON d.adrelid = c.oid AND d.adnum = a.attnum
      LEFT   JOIN pg_collation AS o ON o.oid = a.attcollation LEFT JOIN pg_namespace AS l ON l.oid = o.collnamespace
      LEFT   JOIN pg_sequence AS s ON a.attidentity <> '' AND s.seqrelid = pg_get_serial_sequence(format('%I.%I', n.nspname, c.relname), a.attname)::regclass
      WHERE  c.relkind IN ('r', 'p') AND c.relpersistence <> 't' AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_class'::regclass AND e.objid = c.oid AND e.deptype = 'e')
      ORDER  BY 1, 2, 3) AS q;
  ELSIF p_object_type = 3 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, c.relname AS table_name, x.relname AS index_name, m.amname AS type_desc, i.indisunique AS is_unique, i.indisprimary AS is_primary_key,
             k.oid IS NOT NULL AND NOT i.indisprimary AS is_unique_constraint, i.indpred IS NOT NULL AS has_filter, coalesce(pg_get_expr(i.indpred, i.indrelid), '') AS filter_definition,
             CASE x.relkind WHEN 'I' THEN replace(pg_get_indexdef(i.indexrelid), ' ON ONLY ', ' ON ') ELSE pg_get_indexdef(i.indexrelid) END AS index_definition, pg_get_constraintdef(k.oid) AS constraint_definition
      FROM   pg_index AS i JOIN pg_class AS x ON x.oid = i.indexrelid JOIN pg_am AS m ON m.oid = x.relam
      JOIN   pg_class AS c ON c.oid = i.indrelid AND c.relkind IN ('r', 'p', 'm') AND c.relpersistence <> 't' JOIN pg_namespace AS n ON n.oid = c.relnamespace
      LEFT   JOIN pg_constraint AS k ON k.conindid = i.indexrelid AND k.conrelid = c.oid AND k.contype IN ('p', 'u', 'x')
      WHERE  n.nspname !~ '^pg_' AND n.nspname <> 'information_schema' AND NOT x.relispartition
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_class'::regclass AND e.objid = c.oid AND e.deptype = 'e')
      ORDER  BY 1, 2, 3) AS q;
  ELSIF p_object_type = 4 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, c.relname AS table_name, x.relname AS index_name, g.no AS index_column_id, pg_get_indexdef(i.indexrelid, g.no, true) AS column_name,
             CASE WHEN g.no <= i.indnkeyatts THEN g.no ELSE 0 END AS key_ordinal, coalesce((i.indoption[g.no - 1] & 1) = 1, false) AS is_descending_key, g.no > i.indnkeyatts AS is_included_column
      FROM   pg_index AS i JOIN pg_class AS x ON x.oid = i.indexrelid
      JOIN   pg_class AS c ON c.oid = i.indrelid AND c.relkind IN ('r', 'p', 'm') AND c.relpersistence <> 't' JOIN pg_namespace AS n ON n.oid = c.relnamespace
      CROSS  JOIN LATERAL generate_series(1, i.indnatts::integer) AS g(no)
      WHERE  n.nspname !~ '^pg_' AND n.nspname <> 'information_schema' AND NOT x.relispartition
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_class'::regclass AND e.objid = c.oid AND e.deptype = 'e')
      ORDER  BY 1, 2, 3, 4) AS q;
  ELSIF p_object_type = 5 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, c.relname AS type_name, obj_description(c.reltype, 'pg_type') AS comment
      FROM   pg_class AS c JOIN pg_namespace AS n ON n.oid = c.relnamespace
      WHERE  c.relkind = 'c' AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_type'::regclass AND e.objid = c.reltype AND e.deptype = 'e')
      ORDER  BY 1, 2) AS q;
  ELSIF p_object_type = 6 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, c.relname AS type_name, a.attnum AS column_id, a.attname AS column_name, format_type(a.atttypid, a.atttypmod) AS data_type
      FROM   pg_class AS c JOIN pg_namespace AS n ON n.oid = c.relnamespace JOIN pg_attribute AS a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
      WHERE  c.relkind = 'c' AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_type'::regclass AND e.objid = c.reltype AND e.deptype = 'e')
      ORDER  BY 1, 2, 3) AS q;
  ELSIF p_object_type = 7 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, p.proname AS procedure_name, pg_get_function_identity_arguments(p.oid) AS arguments, pg_get_functiondef(p.oid) AS procedure_definition
      FROM   pg_proc AS p JOIN pg_namespace AS n ON n.oid = p.pronamespace JOIN pg_language AS l ON l.oid = p.prolang AND l.lanname NOT IN ('c', 'internal')
      WHERE  p.prokind = 'p' AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_proc'::regclass AND e.objid = p.oid AND e.deptype = 'e')
      ORDER  BY 1, 2, 3) AS q;
  ELSIF p_object_type = 8 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, p.proname AS function_name, pg_get_function_identity_arguments(p.oid) AS arguments, pg_get_functiondef(p.oid) AS function_definition
      FROM   pg_proc AS p JOIN pg_namespace AS n ON n.oid = p.pronamespace JOIN pg_language AS l ON l.oid = p.prolang AND l.lanname NOT IN ('c', 'internal')
      WHERE  p.prokind IN ('f', 'w') AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_proc'::regclass AND e.objid = p.oid AND e.deptype = 'e')
      ORDER  BY 1, 2, 3) AS q;
  ELSIF p_object_type = 9 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, c.relname AS sequence_name, format_type(s.seqtypid, NULL) AS data_type, s.seqstart AS start_value, s.seqincrement AS increment,
             s.seqmin AS minimum_value, s.seqmax AS maximum_value, s.seqcache AS cache_size, s.seqcycle AS is_cycling,
             (SELECT format('%s.%I', d.refobjid::regclass, a.attname) FROM pg_depend AS d JOIN pg_attribute AS a ON a.attrelid = d.refobjid AND a.attnum = d.refobjsubid
              WHERE d.classid = 'pg_class'::regclass AND d.objid = c.oid AND d.refclassid = 'pg_class'::regclass AND d.deptype = 'a') AS owned_by
      FROM   pg_sequence AS s JOIN pg_class AS c ON c.oid = s.seqrelid AND c.relpersistence <> 't' JOIN pg_namespace AS n ON n.oid = c.relnamespace
      WHERE  n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_class'::regclass AND e.objid = c.oid AND e.deptype IN ('e', 'i'))
      ORDER  BY 1, 2) AS q;
  ELSIF p_object_type = 10 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS parent_schema_name, c.relname AS parent_name, t.tgname AS trigger_name, pg_get_triggerdef(t.oid) AS trigger_definition, t.tgenabled = 'D' AS is_disabled
      FROM   pg_trigger AS t JOIN pg_class AS c ON c.oid = t.tgrelid JOIN pg_namespace AS n ON n.oid = c.relnamespace
      WHERE  NOT t.tgisinternal AND t.tgparentid = 0 AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      ORDER  BY 1, 2, 3) AS q;
  ELSIF p_object_type = 11 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, pg_get_userbyid(n.nspowner) AS owner_name
      FROM   pg_namespace AS n WHERE n.nspname !~ '^pg_' AND n.nspname NOT IN ('public', 'information_schema')
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_namespace'::regclass AND e.objid = n.oid AND e.deptype = 'e')
      ORDER  BY 1) AS q;
  ELSIF p_object_type = 12 THEN     -- DOMAIN, ENUM
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, t.typname AS type_name, CASE t.typtype WHEN 'd' THEN 'DOMAIN' ELSE 'ENUM' END AS kind,
             CASE t.typtype WHEN 'd' THEN format_type(t.typbasetype, t.typtypmod) END AS base_type, NOT t.typnotnull AS is_nullable, t.typdefault AS default_definition,
             CASE t.typtype
               WHEN 'd' THEN (SELECT string_agg(format('CONSTRAINT %I %s', k.conname, pg_get_constraintdef(k.oid)), ' ' ORDER BY k.conname) FROM pg_constraint AS k WHERE k.contypid = t.oid AND k.contype = 'c')
               ELSE (SELECT string_agg(quote_literal(v.enumlabel), ', ' ORDER BY v.enumsortorder) FROM pg_enum AS v WHERE v.enumtypid = t.oid) END AS type_definition
      FROM   pg_type AS t JOIN pg_namespace AS n ON n.oid = t.typnamespace
      WHERE  t.typtype IN ('d', 'e') AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_type'::regclass AND e.objid = t.oid AND e.deptype = 'e')
      ORDER  BY 1, 2) AS q;
  ELSIF p_object_type = 13 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, c.relname AS view_name, c.relkind = 'm' AS is_materialized, array_to_string(c.reloptions, ', ') AS options, pg_get_viewdef(c.oid) AS view_definition
      FROM   pg_class AS c JOIN pg_namespace AS n ON n.oid = c.relnamespace
      WHERE  c.relkind IN ('v', 'm') AND c.relpersistence <> 't' AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_class'::regclass AND e.objid = c.oid AND e.deptype = 'e')
      ORDER  BY 1, 2) AS q;
  ELSIF p_object_type = 14 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, c.relname AS table_name, k.conname AS fk_name, k.confrelid::regclass::text AS ref_table_name, pg_get_constraintdef(k.oid) AS fk_definition, NOT k.convalidated AS is_not_trusted
      FROM   pg_constraint AS k JOIN pg_class AS c ON c.oid = k.conrelid JOIN pg_namespace AS n ON n.oid = c.relnamespace
      WHERE  k.contype = 'f' AND k.conparentid = 0 AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      ORDER  BY 1, 2, 3) AS q;
  ELSIF p_object_type = 15 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT n.nspname AS schema_name, c.relname AS table_name, k.conname AS constraint_name, pg_get_constraintdef(k.oid) AS check_definition, NOT k.convalidated AS is_not_trusted
      FROM   pg_constraint AS k JOIN pg_class AS c ON c.oid = k.conrelid JOIN pg_namespace AS n ON n.oid = c.relnamespace
      WHERE  k.contype = 'c' AND k.coninhcount = 0 AND n.nspname !~ '^pg_' AND n.nspname <> 'information_schema'
      ORDER  BY 1, 2, 3) AS q;
  ELSIF p_object_type = 16 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT e.extname AS extension_name, n.nspname AS schema_name FROM pg_extension AS e JOIN pg_namespace AS n ON n.oid = e.extnamespace WHERE e.extname <> 'plpgsql' ORDER BY 1) AS q;
  ELSIF p_object_type = 17 THEN
    SELECT json_agg(q) INTO v_json FROM (
      SELECT t.evtname AS trigger_name,
             format('CREATE EVENT TRIGGER %I ON %s%s EXECUTE FUNCTION %s()', t.evtname, t.evtevent,
                    (SELECT ' WHEN TAG IN (' || string_agg(quote_literal(g), ', ') || ')' FROM unnest(t.evttags) AS g), t.evtfoid::regproc) AS trigger_definition, t.evtenabled = 'D' AS is_disabled
      FROM   pg_event_trigger AS t
      WHERE  NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_event_trigger'::regclass AND e.objid = t.oid AND e.deptype = 'e')
      ORDER  BY 1) AS q;
  ELSE
    RAISE EXCEPTION '없는 개체 종류 번호입니다 (1~17): %', p_object_type USING ERRCODE = 'CF005';
  END IF;

  RETURN coalesce(v_json, '[]'::json);
END;
$$;