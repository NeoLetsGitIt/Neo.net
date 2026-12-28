-- [Maintenance] 무결성 검사 (amcheck)   (SQL Server: dbo.uspMaintIntegrityCheck / DBCC CHECKDB)
--   amcheck 확장이 필요하다 (CREATE EXTENSION amcheck). 없으면 SKIPPED. 손상이 있으면 그 건이 FAILED 가 된다. 고치지는 않는다.
--     p_check_command : ALL / HEAP(테이블 — verify_heapam) / INDEX(B-tree — bt_index_check)
--     p_physical_only : true 면 인덱스와 테이블 행을 서로 맞춰 보지 않는다 (빠름)
--   잠금은 가볍지만(읽기 · 쓰기 가능) 테이블과 인덱스를 전부 읽는다.  오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_maint_integrity_check(
  p_check_command       text    DEFAULT 'ALL',
  p_physical_only       boolean DEFAULT false,
  p_table_filter        text    DEFAULT NULL,
  p_execute             boolean DEFAULT false,
  p_time_limit_minutes  integer DEFAULT NULL
)
RETURNS TABLE (
  seq integer, database_name text, object_name text, action text, status text,
  duration_ms bigint, detail text, command text, error_message text
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_start  timestamptz := clock_timestamp();
  v_kind   text := upper(p_check_command);
  v_ext    text := (SELECT quote_ident(n.nspname) FROM pg_extension AS e JOIN pg_namespace AS n ON n.oid = e.extnamespace WHERE e.extname = 'amcheck');
BEGIN
  IF v_kind IS NULL OR v_kind NOT IN ('ALL', 'HEAP', 'INDEX') THEN
    RAISE EXCEPTION 'p_check_command 는 ALL / HEAP / INDEX 입니다.' USING ERRCODE = 'CF002';
  END IF;

  PERFORM usp_maint_queue_create();

  IF v_ext IS NULL THEN
    INSERT INTO tmp_maint_queue (action, detail) VALUES ('CHECK', 'amcheck 확장이 없음 - CREATE EXTENSION amcheck; 후 다시 실행');
  ELSE
    INSERT INTO tmp_maint_queue (object_name, action, detail, command)
    SELECT c.oid::regclass::text, CASE c.relkind WHEN 'i' THEN 'CHECK_INDEX' ELSE 'CHECK_HEAP' END, pg_size_pretty(pg_relation_size(c.oid)),
           CASE c.relkind
             WHEN 'i' THEN format('SELECT %s.bt_index_check(%L::regclass, %L)', v_ext, c.oid::regclass, NOT coalesce(p_physical_only, false))
             ELSE format('DO $chk$ DECLARE m text; BEGIN SELECT string_agg(format(''block %%s offset %%s: %%s'', blkno, offnum, msg), ''; '') INTO m '
                      || 'FROM %s.verify_heapam(%L::regclass); IF m IS NOT NULL THEN RAISE EXCEPTION ''손상 발견: %%'', left(m, 2000) USING ERRCODE = ''data_corrupted''; END IF; END $chk$',
                         v_ext, c.oid::regclass) END
    FROM   pg_class AS c
    LEFT   JOIN pg_index AS i ON i.indexrelid = c.oid
    JOIN   pg_class AS t ON t.oid = coalesce(i.indrelid, c.oid)
    JOIN   pg_namespace AS n ON n.oid = t.relnamespace AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast')
    WHERE  c.relpersistence = 'p'
    AND    (   (v_kind IN ('ALL', 'HEAP')  AND c.relkind IN ('r', 'm'))
            OR (v_kind IN ('ALL', 'INDEX') AND c.relkind = 'i' AND i.indisvalid AND c.relam = (SELECT oid FROM pg_am WHERE amname = 'btree')))
    AND    (p_table_filter IS NULL OR n.nspname || '.' || t.relname LIKE p_table_filter)
    ORDER  BY c.relkind DESC, pg_relation_size(c.oid) DESC;
  END IF;

  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_maint_integrity_check', p_execute, p_time_limit_minutes, v_start);
END;
$$;