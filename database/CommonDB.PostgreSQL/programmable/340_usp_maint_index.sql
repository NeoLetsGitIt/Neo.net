-- [Maintenance] 인덱스 부풀림 정리 (REINDEX) + 죽은 행 정리 (VACUUM)   (SQL Server: dbo.uspMaintIndex)
--   조각화율 대신 부풀림 비율(bloat)을 쓴다: 예상 크기(행 수 × 평균 키 폭)보다 얼마나 큰가. B-tree 만 계산하는 추정치라
--   ANALYZE 가 오래됐으면 틀릴 수 있다. pgstattuple 확장이 있고 p_exact = true 면 pgstatindex 로 실제 밀도를 잰다 (인덱스 전체를 읽음).
--     부풀림 >= p_fragmentation_high → REINDEX.   만들다 실패한 인덱스(INVALID)는 비율과 상관없이 포함
--       p_online = true(기본) : REINDEX INDEX CONCURRENTLY — 트랜잭션 밖에서만 되므로 MANUAL
--       p_online = false      : REINDEX INDEX — p_execute 로 실행할 수 있지만 그 테이블의 쓰기를 막는다 (함수가 끝날 때까지)
--     p_vacuum : 죽은 행 비율 >= p_fragmentation_low 인 테이블에 VACUUM (ANALYZE) — MANUAL (SQL Server 의 REORGANIZE 자리)
--   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_maint_index(
  p_fragmentation_low   numeric DEFAULT 10,
  p_fragmentation_high  numeric DEFAULT 30,
  p_min_page_count      bigint  DEFAULT 1000,
  p_max_page_count      bigint  DEFAULT NULL,
  p_table_filter        text    DEFAULT NULL,       -- 'schema.table' LIKE 패턴
  p_exact               boolean DEFAULT false,
  p_online              boolean DEFAULT true,
  p_vacuum              boolean DEFAULT true,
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
  v_bloat  numeric;
  r        record;
BEGIN
  IF p_fragmentation_low NOT BETWEEN 0 AND 100 OR p_fragmentation_high NOT BETWEEN 0 AND 100
     OR p_fragmentation_low > p_fragmentation_high OR p_min_page_count < 0 THEN
    RAISE EXCEPTION '인자가 잘못되었습니다. 0 <= p_fragmentation_low <= p_fragmentation_high <= 100, p_min_page_count >= 0' USING ERRCODE = 'CF002';
  END IF;
  IF p_exact AND NOT EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pgstattuple') THEN
    RAISE EXCEPTION 'p_exact = true 는 pgstattuple 확장이 필요합니다 (CREATE EXTENSION pgstattuple).' USING ERRCODE = 'CF002';
  END IF;

  PERFORM usp_maint_queue_create();

  FOR r IN
    SELECT b.*
    FROM   ufn_index_bloat(p_table_filter) AS b
    WHERE  NOT b.is_valid
    OR    (b.access_method = 'btree' AND b.pages >= p_min_page_count AND (p_max_page_count IS NULL OR b.pages <= p_max_page_count))
    ORDER  BY b.is_valid, b.pages DESC
  LOOP
    v_bloat := NULL;
    IF r.is_valid THEN
      IF p_exact THEN
        EXECUTE 'SELECT greatest(0, 90 - avg_leaf_density) FROM pgstatindex($1::regclass)' INTO v_bloat USING r.index_oid;
      ELSE
        v_bloat := r.bloat_pct;
      END IF;
      CONTINUE WHEN coalesce(v_bloat, 0) < p_fragmentation_high;
    END IF;

    INSERT INTO tmp_maint_queue (object_name, action, detail, command, manual)
    VALUES (format('%s (%s)', r.table_name, r.index_name), 'REINDEX',
            CASE WHEN r.is_valid THEN format('bloat %s%% / pages %s / %s', v_bloat, r.pages, pg_size_pretty(r.size_bytes)) ELSE 'INVALID 인덱스' END,
            format('REINDEX INDEX %s%s', CASE WHEN p_online THEN 'CONCURRENTLY ' ELSE '' END, r.index_name), p_online);
  END LOOP;

  IF p_vacuum THEN
    INSERT INTO tmp_maint_queue (object_name, action, detail, command, manual)
    SELECT s.relid::regclass::text, 'VACUUM',
           format('dead %s / live %s (%s%%) / 마지막 vacuum %s', s.n_dead_tup, s.n_live_tup,
                  round(100.0 * s.n_dead_tup / nullif(s.n_dead_tup + s.n_live_tup, 0), 1), coalesce(greatest(s.last_vacuum, s.last_autovacuum)::text, 'never')),
           format('VACUUM (ANALYZE) %s', s.relid::regclass), true
    FROM   pg_stat_user_tables AS s
    JOIN   pg_class AS c ON c.oid = s.relid AND c.relpersistence <> 't'
    WHERE  c.relpages >= p_min_page_count
    AND    (p_max_page_count IS NULL OR c.relpages <= p_max_page_count)
    AND    (p_table_filter IS NULL OR s.schemaname || '.' || s.relname LIKE p_table_filter)
    AND    100.0 * s.n_dead_tup >= p_fragmentation_low * (s.n_dead_tup + s.n_live_tup) AND s.n_dead_tup > 0
    ORDER  BY s.n_dead_tup DESC;
  END IF;

  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_maint_index', p_execute, p_time_limit_minutes, v_start);
END;
$$;

/* TEST CODE
SELECT * FROM usp_maint_index();                                                      -- 계획만
SELECT * FROM usp_maint_index(p_table_filter => 'public.config%', p_min_page_count => 0, p_online => false, p_execute => true);
*/