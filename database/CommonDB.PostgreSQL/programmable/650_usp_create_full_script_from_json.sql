-- [Model] 명세 문서로 개체 생성 스크립트를 만들고, 대상 DB 를 주면 거기에 만든다   (SQL Server: dbo.uspCreateFullScriptFromXml)
--   p_target_catalog_name = NULL 이면 스크립트만 만든다 (status = 'SCRIPT').
--   지정하면 같은 서버의 그 DB(빈 DB 전제)에 dblink 로 만든다: CREATE EXTENSION dblink 필요. 암호가 필요한 서버면 p_connection 에 연결 문자열을 준다.
--   순서(phase): 10 SCHEMA  11 소유자  15 EXTENSION  20 DOMAIN · ENUM  30 TYPE  40 SEQUENCE  45 FUNCTION  50 TABLE  51 시퀀스 소유  52 설명  55 VIEW
--                60 PK · UNIQUE · INDEX  70 FOREIGN_KEY  80 CHECK  85 PROCEDURE  90 TRIGGER  91 비활성화  95 EVENT TRIGGER  96 비활성화
--   의존성 때문에 실패한 문장은 다음 패스에서 다시 시도하고, 한 패스에서 아무것도 성공하지 못하면 멈춘다. 이벤트 트리거는 맨 끝에 한 번만 실행한다.
--   결과: 실행한 순서대로 (실패는 뒤에, status = 'FAILED').   스크립트 하나로: SELECT string_agg(statement, E';\n\n' ORDER BY seq) || ';' FROM usp_create_full_script_from_json(...)
--   오류: CF002 문서 없음 / 대상 DB 없음
CREATE OR REPLACE FUNCTION usp_create_full_script_from_json(
  p_schema               json,
  p_target_catalog_name  text DEFAULT NULL,
  p_connection           text DEFAULT NULL    -- 예: 'host=localhost user=postgres password=...'
)
RETURNS TABLE (seq bigint, phase integer, object_type text, object_name text, statement text, status text, message text)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  s         record;
  v_order   integer := 0;
  v_done    integer;
  v_events  boolean;
  v_sch     text;
BEGIN
  IF p_schema IS NULL THEN
    RAISE EXCEPTION 'p_schema 가 비어 있습니다.' USING ERRCODE = 'CF002';
  ELSIF p_target_catalog_name IS NOT NULL AND NOT EXISTS (SELECT 1 FROM pg_database AS d WHERE d.datname = p_target_catalog_name) THEN
    RAISE EXCEPTION '대상 DB(%)가 없습니다.', p_target_catalog_name USING ERRCODE = 'CF002';
  END IF;

  CREATE TEMP TABLE IF NOT EXISTS tmp_model_statement (
    id integer GENERATED ALWAYS AS IDENTITY, phase integer, object_type text, object_name text, statement text, status text DEFAULT 'SCRIPT', exec_order integer, message text
  ) ON COMMIT DELETE ROWS;
  DELETE FROM tmp_model_statement;

  INSERT INTO tmp_model_statement (phase, object_type, object_name, statement)
  SELECT x.phase, x.object_type, x.object_name, x.statement FROM (
    SELECT 10, 'SCHEMA', format('%I', j.schema_name), format('CREATE SCHEMA %I', j.schema_name), 1
    FROM   json_to_recordset(p_schema -> 'SCHEMA_LIST') AS j(schema_name text)
    UNION ALL
    SELECT 11, 'SCHEMA_OWNER', format('%I', j.schema_name), format('ALTER SCHEMA %I OWNER TO %I', j.schema_name, j.owner_name), 1
    FROM   json_to_recordset(p_schema -> 'SCHEMA_LIST') AS j(schema_name text, owner_name text) WHERE j.owner_name <> current_user
    UNION ALL
    SELECT 15, 'EXTENSION', format('%I', j.extension_name), format('CREATE EXTENSION %I SCHEMA %I', j.extension_name, j.schema_name), 1
    FROM   json_to_recordset(p_schema -> 'EXTENSION_LIST') AS j(extension_name text, schema_name text)
    UNION ALL
    SELECT 20, 'ALIAS_TYPE', format('%I.%I', j.schema_name, j.type_name),
           CASE j.kind WHEN 'ENUM' THEN format('CREATE TYPE %I.%I AS ENUM (%s)', j.schema_name, j.type_name, j.type_definition)
                ELSE format('CREATE DOMAIN %I.%I AS %s%s%s%s', j.schema_name, j.type_name, j.base_type, ' DEFAULT ' || j.default_definition, CASE WHEN NOT j.is_nullable THEN ' NOT NULL' END, ' ' || j.type_definition) END, 1
    FROM   json_to_recordset(p_schema -> 'ALIAS_TYPE_LIST') AS j(schema_name text, type_name text, kind text, base_type text, is_nullable boolean, default_definition text, type_definition text)
    UNION ALL
    SELECT 30, 'TYPE', format('%I.%I', j.schema_name, j.type_name),
           format('CREATE TYPE %I.%I AS (%s)', j.schema_name, j.type_name,
                  (SELECT string_agg(format('%I %s', c.column_name, c.data_type), ', ' ORDER BY c.column_id)
                   FROM json_to_recordset(p_schema -> 'TYPE_COLUMN_LIST') AS c(schema_name text, type_name text, column_id integer, column_name text, data_type text)
                   WHERE c.schema_name = j.schema_name AND c.type_name = j.type_name)), 1
    FROM   json_to_recordset(p_schema -> 'TYPE_LIST') AS j(schema_name text, type_name text)
    UNION ALL
    SELECT v.phase, 'SEQUENCE', format('%I.%I', j.schema_name, j.sequence_name), v.statement, 1
    FROM   json_to_recordset(p_schema -> 'SEQUENCE_LIST') AS j(schema_name text, sequence_name text, data_type text, start_value text, increment text, minimum_value text, maximum_value text, cache_size text, is_cycling boolean, owned_by text)
    CROSS  JOIN LATERAL (VALUES (40, format('CREATE SEQUENCE %I.%I AS %s INCREMENT BY %s MINVALUE %s MAXVALUE %s START WITH %s CACHE %s%s', j.schema_name, j.sequence_name, j.data_type, j.increment,
                                            j.minimum_value, j.maximum_value, j.start_value, j.cache_size, CASE WHEN j.is_cycling THEN ' CYCLE' END)),
                                (51, format('ALTER SEQUENCE %I.%I OWNED BY ', j.schema_name, j.sequence_name) || j.owned_by)) AS v(phase, statement)
    WHERE  v.statement IS NOT NULL
    UNION ALL
    SELECT 45, 'FUNCTION', format('%I.%I(%s)', j.schema_name, j.function_name, j.arguments), btrim(j.function_definition, E' \n'), 1
    FROM   json_to_recordset(p_schema -> 'FUNCTION_LIST') AS j(schema_name text, function_name text, arguments text, function_definition text)
    UNION ALL
    SELECT 50, 'TABLE', format('%I.%I', j.schema_name, j.table_name),
           format('CREATE %sTABLE %I.%I %s%s%s', CASE WHEN j.is_unlogged THEN 'UNLOGGED ' END, j.schema_name, j.table_name,
                  CASE WHEN j.partition_of IS NOT NULL THEN format('PARTITION OF %s %s', j.partition_of, j.partition_bound)
                       ELSE '(' || coalesce((SELECT string_agg(E'\n  ' || format('%I %s', c.col_name, c.col_type) || coalesce(' COLLATE ' || c.collation_name, '')
                                                               || CASE WHEN c.is_computed THEN format(' GENERATED ALWAYS AS (%s) STORED', c.computed_definition)
                                                                       WHEN c.is_identity THEN format(' GENERATED %s AS IDENTITY (START WITH %s INCREMENT BY %s)', c.identity_generation, c.identity_seed, c.identity_increment)
                                                                       ELSE coalesce(' DEFAULT ' || c.default_definition, '') END
                                                               || CASE WHEN c.is_nullable THEN '' ELSE ' NOT NULL' END, ',' ORDER BY c.column_id)
                                             FROM json_to_recordset(p_schema -> 'TABLE_COLUMN_LIST') AS c(schema_name text, table_name text, column_id integer, col_name text, col_type text, is_nullable boolean, is_identity boolean,
                                                    identity_generation text, identity_seed text, identity_increment text, collation_name text, is_computed boolean, computed_definition text, default_definition text)
                                             WHERE c.schema_name = j.schema_name AND c.table_name = j.table_name), '') || E'\n)' END,
                  ' PARTITION BY ' || j.partition_key, ' WITH (' || nullif(j.options, '') || ')'), CASE WHEN j.partition_of IS NULL THEN 1 ELSE 2 END
    FROM   json_to_recordset(p_schema -> 'TABLE_LIST') AS j(schema_name text, table_name text, is_unlogged boolean, options text, partition_key text, partition_of text, partition_bound text)
    UNION ALL
    SELECT 52, 'COMMENT', format('%I.%I', j.schema_name, j.table_name), format('COMMENT ON TABLE %I.%I IS %L', j.schema_name, j.table_name, j.comment), 1
    FROM   json_to_recordset(p_schema -> 'TABLE_LIST') AS j(schema_name text, table_name text, comment text) WHERE j.comment IS NOT NULL
    UNION ALL
    SELECT 52, 'COMMENT', format('%I.%I.%I', j.schema_name, j.table_name, j.col_name), format('COMMENT ON COLUMN %I.%I.%I IS %L', j.schema_name, j.table_name, j.col_name, j.comment), 2
    FROM   json_to_recordset(p_schema -> 'TABLE_COLUMN_LIST') AS j(schema_name text, table_name text, col_name text, comment text) WHERE j.comment IS NOT NULL
    UNION ALL
    SELECT 55, 'VIEW', format('%I.%I', j.schema_name, j.view_name),
           format('CREATE %sVIEW %I.%I%s AS %s', CASE WHEN j.is_materialized THEN 'MATERIALIZED ' END, j.schema_name, j.view_name, ' WITH (' || nullif(j.options, '') || ')', btrim(j.view_definition, E' ;\n')), 1
    FROM   json_to_recordset(p_schema -> 'VIEW_LIST') AS j(schema_name text, view_name text, is_materialized boolean, options text, view_definition text)
    UNION ALL
    SELECT 60, 'INDEX', format('%I.%I', j.schema_name, j.index_name),
           coalesce(format('ALTER TABLE %I.%I ADD CONSTRAINT %I ', j.schema_name, j.table_name, j.index_name) || j.constraint_definition, j.index_definition), CASE WHEN j.is_primary_key THEN 1 ELSE 2 END
    FROM   json_to_recordset(p_schema -> 'INDEX_LIST') AS j(schema_name text, table_name text, index_name text, is_primary_key boolean, index_definition text, constraint_definition text)
    UNION ALL
    SELECT 70, 'FOREIGN_KEY', format('%I.%I', j.schema_name, j.fk_name), format('ALTER TABLE %I.%I ADD CONSTRAINT %I %s', j.schema_name, j.table_name, j.fk_name, j.fk_definition), 1
    FROM   json_to_recordset(p_schema -> 'FOREIGN_KEY_LIST') AS j(schema_name text, table_name text, fk_name text, fk_definition text)
    UNION ALL
    SELECT 80, 'CHECK_CONSTRAINT', format('%I.%I', j.schema_name, j.constraint_name), format('ALTER TABLE %I.%I ADD CONSTRAINT %I %s', j.schema_name, j.table_name, j.constraint_name, j.check_definition), 1
    FROM   json_to_recordset(p_schema -> 'CHECK_CONSTRAINT_LIST') AS j(schema_name text, table_name text, constraint_name text, check_definition text)
    UNION ALL
    SELECT 85, 'PROCEDURE', format('%I.%I(%s)', j.schema_name, j.procedure_name, j.arguments), btrim(j.procedure_definition, E' \n'), 1
    FROM   json_to_recordset(p_schema -> 'PROCEDURE_LIST') AS j(schema_name text, procedure_name text, arguments text, procedure_definition text)
    UNION ALL
    SELECT v.phase, 'TRIGGER', format('%I.%I.%I', j.parent_schema_name, j.parent_name, j.trigger_name), v.statement, 1
    FROM   json_to_recordset(p_schema -> 'TRIGGER_LIST') AS j(parent_schema_name text, parent_name text, trigger_name text, trigger_definition text, is_disabled boolean)
    CROSS  JOIN LATERAL (VALUES (90, j.trigger_definition), (91, CASE WHEN j.is_disabled THEN format('ALTER TABLE %I.%I DISABLE TRIGGER %I', j.parent_schema_name, j.parent_name, j.trigger_name) END)) AS v(phase, statement)
    WHERE  v.statement IS NOT NULL
    UNION ALL
    SELECT v.phase, 'DATABASE_TRIGGER', format('%I', j.trigger_name), v.statement, 1
    FROM   json_to_recordset(p_schema -> 'DATABASE_TRIGGER_LIST') AS j(trigger_name text, trigger_definition text, is_disabled boolean)
    CROSS  JOIN LATERAL (VALUES (95, j.trigger_definition), (96, CASE WHEN j.is_disabled THEN format('ALTER EVENT TRIGGER %I DISABLE', j.trigger_name) END)) AS v(phase, statement)
    WHERE  v.statement IS NOT NULL) AS x(phase, object_type, object_name, statement, sub)
  ORDER  BY x.phase, x.sub, x.object_name;

  IF p_target_catalog_name IS NOT NULL THEN
    SELECT format('%I', n.nspname) INTO v_sch FROM pg_extension AS e JOIN pg_namespace AS n ON n.oid = e.extnamespace WHERE e.extname = 'dblink';
    IF v_sch IS NULL THEN
      RAISE EXCEPTION '대상 DB 에 만들려면 dblink 확장이 필요합니다 (CREATE EXTENSION dblink).' USING ERRCODE = 'CF002';
    END IF;

    EXECUTE format('SELECT %s.dblink_connect(%L, %L)', v_sch, 'neo_model', concat_ws(' ', coalesce(p_connection, format('port=%s user=%s', current_setting('port'), quote_literal(current_user))), 'dbname=' || quote_literal(p_target_catalog_name)));
    BEGIN
      EXECUTE format('SELECT %s.dblink_exec(%L, %L)', v_sch, 'neo_model', 'SET check_function_bodies = off');
      UPDATE tmp_model_statement SET status = 'PENDING';

      FOREACH v_events IN ARRAY ARRAY[false, true] LOOP
        LOOP
          v_done := 0;
          FOR s IN SELECT * FROM tmp_model_statement AS m WHERE m.status <> 'DONE' AND (m.phase >= 95) = v_events ORDER BY m.id LOOP
            BEGIN
              EXECUTE format('SELECT %s.dblink_exec(%L, %L)', v_sch, 'neo_model', s.statement);
              v_done := v_done + 1;
              v_order := v_order + 1;
              UPDATE tmp_model_statement AS m SET status = 'DONE', exec_order = v_order, message = NULL WHERE m.id = s.id;
            EXCEPTION WHEN OTHERS THEN
              UPDATE tmp_model_statement AS m SET status = 'FAILED', message = SQLSTATE || ' ' || SQLERRM WHERE m.id = s.id;
            END;
          END LOOP;
          EXIT WHEN v_done = 0 OR v_events;
        END LOOP;
      END LOOP;
    EXCEPTION WHEN OTHERS THEN
      EXECUTE format('SELECT %s.dblink_disconnect(%L)', v_sch, 'neo_model');
      RAISE;
    END;
    EXECUTE format('SELECT %s.dblink_disconnect(%L)', v_sch, 'neo_model');
  END IF;

  RETURN QUERY SELECT row_number() OVER (ORDER BY m.exec_order NULLS LAST, m.id), m.phase, m.object_type, m.object_name, m.statement, m.status, m.message
               FROM tmp_model_statement AS m ORDER BY 1;
END;
$$;
