-- [Maintenance] 위험한 설정 교정   (SQL Server: dbo.uspMaintDatabaseOption)
--   SQL Server 의 AUTO_SHRINK / AUTO_CLOSE / PAGE_VERIFY 자리에, PostgreSQL 에서 같은 위험을 만드는 설정을 본다. 이미 권장값이면 명령을 만들지 않는다.
--     p_fix_server_settings : fsync / full_page_writes / autovacuum / track_counts = off → on.  서버 전체 설정(ALTER SYSTEM)이라 MANUAL
--     p_fix_autovacuum      : 자동 vacuum 을 꺼 둔 테이블 (현재 DB) → 켬
--     p_fix_idle_timeout    : idle_in_transaction_session_timeout 이 0(무제한)인 DB → 10분. 앱 연결이 끊길 수 있어 기본은 끔
--   오류: CF002 대상 DB 없음
CREATE OR REPLACE FUNCTION usp_maint_database_option(
  p_databases            text    DEFAULT NULL,       -- p_fix_idle_timeout 대상
  p_fix_server_settings  boolean DEFAULT true,
  p_fix_autovacuum       boolean DEFAULT true,
  p_fix_idle_timeout     boolean DEFAULT false,
  p_execute              boolean DEFAULT false
)
RETURNS TABLE (
  seq integer, database_name text, object_name text, action text, status text,
  duration_ms bigint, detail text, command text, error_message text
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  IF NOT EXISTS (SELECT 1 FROM usp_maint_database_list(p_databases)) THEN
    RAISE EXCEPTION '대상 DB 가 없습니다: %', p_databases USING ERRCODE = 'CF002';
  END IF;

  PERFORM usp_maint_queue_create();

  IF p_fix_server_settings THEN
    INSERT INTO tmp_maint_queue (database_name, object_name, action, detail, command, manual)
    SELECT '(서버 전체)', s.name, 'ALTER_SYSTEM', format('%s = off → on (적용: SELECT pg_reload_conf())', s.name), format('ALTER SYSTEM SET %I = on', s.name), true
    FROM   pg_settings AS s
    WHERE  s.name IN ('fsync', 'full_page_writes', 'autovacuum', 'track_counts') AND s.setting = 'off'
    ORDER  BY s.name;
  END IF;

  IF p_fix_autovacuum THEN
    INSERT INTO tmp_maint_queue (object_name, action, detail, command)
    SELECT c.oid::regclass::text, 'AUTOVACUUM_ON', 'autovacuum_enabled = false → 기본값(켬)',
           format('ALTER TABLE %s RESET (autovacuum_enabled)', c.oid::regclass)
    FROM   pg_class AS c
    WHERE  c.relkind IN ('r', 'm') AND c.relpersistence <> 't'
    AND    EXISTS (SELECT 1 FROM pg_options_to_table(c.reloptions) AS o
                   WHERE o.option_name = 'autovacuum_enabled' AND lower(o.option_value) IN ('false', 'off', '0', 'no'))
    ORDER  BY 1;
  END IF;

  IF p_fix_idle_timeout THEN
    INSERT INTO tmp_maint_queue (database_name, object_name, action, detail, command)
    SELECT l.database_name, 'idle_in_transaction_session_timeout', 'IDLE_TX_TIMEOUT', '0(무제한) → 10min (새 연결부터)',
           format('ALTER DATABASE %I SET idle_in_transaction_session_timeout = %L', l.database_name, '10min')
    FROM   usp_maint_database_list(p_databases) AS l
    WHERE  (SELECT s.reset_val FROM pg_settings AS s WHERE s.name = 'idle_in_transaction_session_timeout') = '0'
    AND    NOT EXISTS (SELECT 1 FROM pg_db_role_setting AS r, unnest(r.setconfig) AS c
                       WHERE r.setdatabase = l.database_id AND r.setrole = 0
                       AND   c LIKE 'idle_in_transaction_session_timeout=%' AND c <> 'idle_in_transaction_session_timeout=0');
  END IF;

  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_maint_database_option', p_execute);
END;
$$;