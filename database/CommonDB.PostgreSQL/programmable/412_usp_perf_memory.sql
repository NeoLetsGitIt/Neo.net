-- [Performance] 03 메모리 / 공유 버퍼 / 작업 메모리   (SQL Server: dbo.uspPerfMemory)
--   [A] 메모리 설정 [B] 버퍼 적중률 [C] 공유 메모리 사용처 [D] DB별 버퍼 점유 [E] 임시 파일로 넘친 양 [F] 버퍼 부족 신호
--   [D1] 객체별 버퍼 점유 [D2] 활동 상위 테이블의 적중률 [D3] 작업 메모리 부족 쿼리 [D4] 이 세션의 준비된 문장 · 통계 저장소 [D5] 이 세션의 메모리
--   ※ [D] [D1] 은 pg_buffercache 확장으로 버퍼 전체를 훑는다.
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_memory(
  p_section  text DEFAULT NULL,
  p_hot_table_count  integer DEFAULT 10,   -- [D2] 활동 상위 몇 개 테이블
  p_table_filter  text DEFAULT NULL   -- [D2] 테이블 이름 LIKE 패턴
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', '메모리 설정', $q$
SELECT name, pg_size_pretty(setting::bigint * CASE unit WHEN '8kB' THEN 8192 WHEN 'kB' THEN 1024 WHEN 'MB' THEN 1048576 ELSE 1 END) AS size
FROM   pg_settings WHERE name IN ('shared_buffers', 'effective_cache_size', 'work_mem', 'maintenance_work_mem', 'temp_buffers', 'wal_buffers', 'logical_decoding_work_mem') ORDER BY name
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', 'DB별 버퍼 적중률 (OLTP 는 99% 이상이 보통)', $q$
SELECT datname, blks_hit, blks_read, round(100.0 * blks_hit / nullif(blks_hit + blks_read, 0), 2) AS hit_pct FROM pg_stat_database WHERE blks_hit + blks_read > 0 ORDER BY blks_read DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', '공유 메모리 사용처 상위 15', $q$
SELECT coalesce(name, '(남은 공간)') AS name, pg_size_pretty(allocated_size) AS size FROM pg_shmem_allocations ORDER BY allocated_size DESC LIMIT 15
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D', 'DB별 버퍼 점유', $q$
SELECT coalesce(d.datname, CASE WHEN b.relfilenode IS NULL THEN '(빈 버퍼)' ELSE '(공용)' END) AS datname, count(*) AS buffers, pg_size_pretty(count(*) * 8192) AS size, count(*) FILTER (WHERE b.isdirty) AS dirty
FROM   pg_buffercache AS b LEFT JOIN pg_database AS d ON d.oid = b.reldatabase GROUP BY 1 ORDER BY 2 DESC
$q$, 'pg_buffercache');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', '임시 파일로 넘친 양 (work_mem 부족)', $q$
SELECT datname, temp_files, pg_size_pretty(temp_bytes) AS temp_size, stats_reset FROM pg_stat_database WHERE temp_files > 0 ORDER BY temp_bytes DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'F', '버퍼 부족 신호', $q$
SELECT buffers_clean, maxwritten_clean, buffers_alloc, stats_reset, CASE WHEN maxwritten_clean > 0 THEN 'bgwriter 가 한도에 걸림 - bgwriter_lru_maxpages 검토' ELSE 'OK' END AS verdict FROM pg_stat_bgwriter
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 이 DB 객체별 버퍼 점유 (상위 25)', $q$
SELECT c.oid::regclass::text AS object, count(*) AS buffers, pg_size_pretty(count(*) * 8192) AS size, round(100.0 * count(*) * 8192 / nullif(pg_relation_size(c.oid), 0), 1) AS cached_pct, round(avg(b.usagecount), 2) AS avg_usage
FROM   pg_buffercache AS b JOIN pg_class AS c ON pg_relation_filenode(c.oid) = b.relfilenode
WHERE  b.reldatabase = (SELECT oid FROM pg_database WHERE datname = current_database()) GROUP BY c.oid ORDER BY 2 DESC LIMIT 25
$q$, 'pg_buffercache');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2', 'DRILL: 활동 상위 테이블의 버퍼 적중률', $q$
SELECT io.relid::regclass::text AS table_name, pg_size_pretty(pg_table_size(io.relid)) AS size, io.heap_blks_read, io.heap_blks_hit,
       round(100.0 * io.heap_blks_hit / nullif(io.heap_blks_hit + io.heap_blks_read, 0), 2) AS heap_hit_pct, round(100.0 * io.idx_blks_hit / nullif(io.idx_blks_hit + io.idx_blks_read, 0), 2) AS index_hit_pct
FROM   pg_statio_user_tables AS io WHERE (($1)[2]::text IS NULL OR io.relname LIKE ($1)[2])
ORDER  BY io.heap_blks_hit + io.heap_blks_read DESC LIMIT ($1)[1]::integer
$q$, NULL, ARRAY[p_hot_table_count::text, p_table_filter]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: 작업 메모리 부족 쿼리 (임시 파일 사용 순)', $q$
SELECT queryid, calls, pg_size_pretty(temp_blks_written * 8192) AS temp_written, pg_size_pretty(temp_blks_written * 8192 / calls) AS avg_temp, round(mean_exec_time::numeric, 2) AS avg_ms, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query
FROM   pg_stat_statements WHERE temp_blks_written > 0 ORDER BY temp_blks_written DESC LIMIT 25
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4-1', 'DRILL: 이 세션의 준비된 문장', $q$
SELECT name, generic_plans, custom_plans, left(statement, 200) AS statement FROM pg_prepared_statements ORDER BY generic_plans + custom_plans DESC LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4-2', 'DRILL: 문장 통계 저장소 (dealloc 이 늘면 pg_stat_statements.max 부족)', $q$
SELECT i.dealloc, i.stats_reset, (SELECT count(*) FROM pg_stat_statements) AS entries, current_setting('pg_stat_statements.max', true) AS max_entries FROM pg_stat_statements_info AS i
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D5', 'DRILL: 이 세션의 메모리 상위 15', $q$
SELECT name, ident, pg_size_pretty(total_bytes) AS total, pg_size_pretty(used_bytes) AS used FROM pg_backend_memory_contexts ORDER BY total_bytes DESC LIMIT 15
$q$);
END;
$$;