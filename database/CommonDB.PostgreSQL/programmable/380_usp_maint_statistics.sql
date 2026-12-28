-- [Maintenance] 통계 갱신 (ANALYZE)   (SQL Server: dbo.uspMaintStatistics)
--   PostgreSQL 통계는 테이블 단위로 갱신한다. 변경량이 임계치를 넘은 테이블만 고른다.
--     p_modification_pct = NULL : 변경 행 > SQRT(1000 * 행 수),   n : 변경 행 >= 행 수 * n / 100
--     p_stale_days = n          : 위와 별개로, 변경이 있고 n 일 넘게 갱신되지 않은 테이블도 포함
--     p_statistics_target       : 샘플 크기 (NULL = default_statistics_target, 1~10000. 샘플 행 = 300 * 값)
--   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_maint_statistics(
  p_modification_pct    numeric DEFAULT NULL,
  p_stale_days          integer DEFAULT NULL,
  p_min_rows            bigint  DEFAULT 0,
  p_table_filter        text    DEFAULT NULL,
  p_statistics_target   integer DEFAULT NULL,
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
  v_start   timestamptz := clock_timestamp();
  v_target  text := current_setting('default_statistics_target');
BEGIN
  IF p_modification_pct NOT BETWEEN 0 AND 100 OR p_stale_days < 0 OR p_statistics_target NOT BETWEEN 1 AND 10000 THEN
    RAISE EXCEPTION '인자가 잘못되었습니다. p_modification_pct 0~100, p_stale_days >= 0, p_statistics_target 1~10000' USING ERRCODE = 'CF002';
  END IF;

  PERFORM usp_maint_queue_create();

  INSERT INTO tmp_maint_queue (object_name, action, detail, command)
  SELECT x.name, 'ANALYZE',
         format('%s / rows %s / modified %s (%s%%) / last %s', x.reason, x.rows, x.mods,
                coalesce(round(100.0 * x.mods / nullif(x.rows, 0), 1)::text, '-'), coalesce(x.last::text, 'never')),
         'ANALYZE ' || x.name
  FROM  (SELECT s.relid::regclass::text AS name, greatest(s.n_live_tup, c.reltuples::bigint, 0) AS rows, s.n_mod_since_analyze AS mods,
                greatest(s.last_analyze, s.last_autoanalyze) AS last,
                CASE WHEN greatest(s.last_analyze, s.last_autoanalyze) IS NULL AND s.n_live_tup > 0 THEN 'never updated'
                     WHEN s.n_mod_since_analyze > 0
                      AND CASE WHEN p_modification_pct IS NULL THEN s.n_mod_since_analyze > sqrt(1000.0 * greatest(s.n_live_tup, 0))
                               ELSE s.n_mod_since_analyze >= s.n_live_tup * p_modification_pct / 100.0 END THEN 'modified'
                     WHEN s.n_mod_since_analyze > 0 AND greatest(s.last_analyze, s.last_autoanalyze) < now() - make_interval(days => p_stale_days) THEN 'stale' END AS reason
         FROM   pg_stat_user_tables AS s
         JOIN   pg_class AS c ON c.oid = s.relid AND c.relpersistence <> 't'
         WHERE  p_table_filter IS NULL OR s.schemaname || '.' || s.relname LIKE p_table_filter) AS x
  WHERE  x.reason IS NOT NULL AND x.rows >= coalesce(p_min_rows, 0)
  ORDER  BY x.rows DESC, x.name;

  IF p_statistics_target IS NOT NULL THEN
    PERFORM set_config('default_statistics_target', p_statistics_target::text, true);
  END IF;

  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_maint_statistics', p_execute, p_time_limit_minutes, v_start);
  PERFORM set_config('default_statistics_target', v_target, true);
END;
$$;
