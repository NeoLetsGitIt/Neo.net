-- [Performance] 12 통계 / 카디널리티 추정   (SQL Server: dbo.uspPerfStatistics)
--   [A] 통계 최신성 [B] 자동 통계 설정 [C] 활동 상위 테이블의 통계 [D] 샘플 크기를 따로 정한 컬럼
--   [D1] 컬럼 분포 (히스토그램) [D3] 통계가 없는 컬럼 [D4] 갱신 스크립트 (출력 전용) [D5] 지금 도는 ANALYZE  ([D2] 추정 오차는 EXPLAIN ANALYZE 로만 볼 수 있음)
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_statistics(
  p_section  text DEFAULT NULL,
  p_hot_table_count  integer DEFAULT 10,   -- [C][D3] 활동 상위 테이블 수
  p_table_filter  text DEFAULT NULL,   -- [C][D3] 테이블 이름 LIKE 패턴
  p_tbl  text DEFAULT NULL,   -- [D1] 테이블 (schema.table). NULL = 변경이 가장 많은 테이블
  p_column  text DEFAULT NULL   -- [D1] 컬럼. NULL = 전부
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', '통계 최신성 (변경률 순)', $q$
SELECT relid::regclass::text AS table_name, n_live_tup, n_mod_since_analyze, round(100.0 * n_mod_since_analyze / nullif(n_live_tup, 0), 1) AS modified_pct, last_analyze, last_autoanalyze FROM pg_stat_user_tables ORDER BY 4 DESC NULLS LAST, 3 DESC LIMIT 50
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', '자동 통계 설정', $q$
SELECT name, setting, unit, source FROM pg_settings WHERE name IN ('autovacuum', 'track_counts', 'autovacuum_analyze_threshold', 'autovacuum_analyze_scale_factor', 'autovacuum_naptime', 'autovacuum_max_workers', 'default_statistics_target') ORDER BY name
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', '활동 상위 테이블의 통계', $q$
SELECT relid::regclass::text AS table_name, coalesce(seq_scan, 0) + coalesce(idx_scan, 0) AS scans, n_tup_ins + n_tup_upd + n_tup_del AS writes, n_live_tup, n_mod_since_analyze, greatest(last_analyze, last_autoanalyze) AS last_analyzed, analyze_count + autoanalyze_count AS analyze_count
FROM   pg_stat_user_tables WHERE (($1)[2]::text IS NULL OR relname LIKE ($1)[2]) ORDER BY coalesce(seq_scan, 0) + coalesce(idx_scan, 0) + n_tup_ins + n_tup_upd + n_tup_del DESC LIMIT ($1)[1]::integer
$q$, NULL, ARRAY[p_hot_table_count::text, p_table_filter, p_tbl, p_column]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D', '샘플 크기를 따로 정한 컬럼', $q$
SELECT a.attrelid::regclass::text AS table_name, a.attname, to_jsonb(a) ->> 'attstattarget' AS statistics_target FROM pg_attribute AS a JOIN pg_class AS c ON c.oid = a.attrelid AND c.relkind IN ('r', 'p') WHERE a.attnum > 0 AND a.attrelid >= 16384 AND coalesce((to_jsonb(a) ->> 'attstattarget')::int, -1) >= 0
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 컬럼 분포', $q$
SELECT s.schemaname || '.' || s.tablename AS table_name, s.attname, s.null_frac, s.avg_width, s.n_distinct, s.correlation, left(s.most_common_vals::text, 300) AS most_common_vals, left(s.most_common_freqs::text, 300) AS most_common_freqs, left(s.histogram_bounds::text, 300) AS histogram_bounds
FROM   pg_stats AS s WHERE to_regclass(format('%I.%I', s.schemaname, s.tablename)) = coalesce(to_regclass(($1)[3]), (SELECT t.relid::regclass FROM pg_stat_user_tables AS t WHERE ($1)[3]::text IS NULL ORDER BY t.n_mod_since_analyze DESC LIMIT 1)) AND (($1)[4]::text IS NULL OR s.attname = ($1)[4]) ORDER BY s.attname
$q$, NULL, ARRAY[p_hot_table_count::text, p_table_filter, p_tbl, p_column]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: 통계가 없는 컬럼 (활동 상위 테이블)', $q$
SELECT t.relid::regclass::text AS table_name, array_agg(a.attname ORDER BY a.attnum) AS columns
FROM  (SELECT relid, schemaname, relname FROM pg_stat_user_tables WHERE n_live_tup > 0 AND (($1)[2]::text IS NULL OR relname LIKE ($1)[2]) ORDER BY coalesce(seq_scan, 0) + coalesce(idx_scan, 0) + n_tup_ins + n_tup_upd + n_tup_del DESC LIMIT ($1)[1]::integer) AS t
JOIN   pg_attribute AS a ON a.attrelid = t.relid AND a.attnum > 0 AND NOT a.attisdropped WHERE NOT EXISTS (SELECT 1 FROM pg_stats AS s WHERE s.schemaname = t.schemaname AND s.tablename = t.relname AND s.attname = a.attname) GROUP BY t.relid
$q$, NULL, ARRAY[p_hot_table_count::text, p_table_filter, p_tbl, p_column]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4', 'DRILL: 통계 갱신 스크립트 (출력 전용)', $q$
SELECT 'ANALYZE ' || relid::regclass || ';' AS script, n_live_tup, n_mod_since_analyze FROM pg_stat_user_tables WHERE n_mod_since_analyze > sqrt(1000.0 * greatest(n_live_tup, 0)) ORDER BY n_mod_since_analyze DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D5', 'DRILL: 지금 도는 ANALYZE', $q$
SELECT pid, datname, relid::regclass::text AS table_name, phase, sample_blks_scanned, sample_blks_total FROM pg_stat_progress_analyze
$q$);
END;
$$;