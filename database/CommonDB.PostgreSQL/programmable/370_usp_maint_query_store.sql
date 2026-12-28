-- [Maintenance] 쿼리 통계 정리 (pg_stat_statements)   (SQL Server: dbo.uspMaintQueryStore)
--   Query Store 자리는 pg_stat_statements 확장이다. 현재 DB 에서 p_stale_days 일 전부터 모았는데 실행이 p_stale_max_executions 번 이하인 문장을 지운다.
--   강제 플랜이 없으므로 SQL Server 판의 (1) 강제 해제 · (3) READ_WRITE 복구는 없다.
--   수집 시작 시각(stats_since)은 PostgreSQL 17 부터 있다. 16 에서는 p_stale_days 를 무시하고 실행 횟수만 본다.
--   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_maint_query_store(
  p_stale_days            integer DEFAULT 30,
  p_stale_max_executions  integer DEFAULT 2,
  p_max_remove_count      integer DEFAULT 1000,
  p_execute               boolean DEFAULT false,
  p_time_limit_minutes    integer DEFAULT NULL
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
  v_ext    text := (SELECT quote_ident(n.nspname) FROM pg_extension AS e JOIN pg_namespace AS n ON n.oid = e.extnamespace WHERE e.extname = 'pg_stat_statements');
BEGIN
  IF p_stale_days < 1 OR p_stale_max_executions < 1 OR p_max_remove_count < 1 THEN
    RAISE EXCEPTION 'p_stale_days, p_stale_max_executions, p_max_remove_count 는 1 이상' USING ERRCODE = 'CF002';
  END IF;

  PERFORM usp_maint_queue_create();

  IF v_ext IS NULL OR current_setting('shared_preload_libraries') NOT LIKE '%pg_stat_statements%' THEN
    INSERT INTO tmp_maint_queue (action, detail)
    VALUES ('SKIP', 'pg_stat_statements 꺼짐 - shared_preload_libraries 에 넣고 재시작한 뒤 CREATE EXTENSION pg_stat_statements');
  ELSE
    EXECUTE format($q$
      INSERT INTO tmp_maint_queue (object_name, action, detail, command)
      SELECT 'query ' || s.queryid, 'REMOVE_QUERY', format('executions %%s / %%s', s.calls, left(regexp_replace(s.query, '\s+', ' ', 'g'), 200)),
             format('SELECT %s.pg_stat_statements_reset(%%s, %%s, %%s)', s.userid, s.dbid, s.queryid)
      FROM   %s.pg_stat_statements AS s
      WHERE  s.dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
      AND    s.calls <= $1
      AND    coalesce((to_jsonb(s) ->> 'stats_since')::timestamptz, '-infinity') < now() - make_interval(days => $2)
      ORDER  BY s.calls, s.queryid
      LIMIT  $3 $q$, v_ext, v_ext)
    USING p_stale_max_executions, coalesce(p_stale_days, 0), p_max_remove_count;
  END IF;

  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_maint_query_store', p_execute, p_time_limit_minutes, v_start);
END;
$$;