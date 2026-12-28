-- [Performance] 04 디스크 I/O   (SQL Server: dbo.uspPerfIo)
--   시간(ms)은 track_io_timing = on 이어야 채워진다.
--   [A] 작업 종류별 I/O [B] DB별 I/O [C] 지금 I/O 를 기다리는 수 [D] 체크포인트 · bgwriter [E] WAL 쓰기
--   [D1] 물리 읽기 상위 쿼리 [D2] 논리 읽기 상위 쿼리 [D3] I/O 대기 세션 [D4] 테이블별 I/O [D5] WAL 을 많이 만드는 쿼리
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_io(
  p_section  text DEFAULT NULL
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', '작업 종류별 I/O (pg_stat_io)', $q$
SELECT backend_type, object, context, reads, round(read_time::numeric, 1) AS read_ms, round((read_time / nullif(reads, 0))::numeric, 3) AS avg_read_ms,
       writes, round(write_time::numeric, 1) AS write_ms, extends, hits, evictions, fsyncs
FROM   pg_stat_io WHERE coalesce(reads, 0) + coalesce(writes, 0) + coalesce(extends, 0) > 0 ORDER BY coalesce(reads, 0) + coalesce(writes, 0) DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', 'DB별 I/O', $q$
SELECT datname, blks_read, pg_size_pretty(blks_read * 8192) AS read_size, round(blk_read_time::numeric, 1) AS read_ms, round(blk_write_time::numeric, 1) AS write_ms, temp_files, pg_size_pretty(temp_bytes) AS temp_size
FROM   pg_stat_database WHERE datname IS NOT NULL ORDER BY blks_read DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', '지금 I/O 를 기다리는 세션 수', $q$
SELECT wait_event, count(*) AS sessions FROM pg_stat_activity WHERE wait_event_type = 'IO' GROUP BY 1 ORDER BY 2 DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D', '체크포인트 · bgwriter', replace($q$
SELECT s.k AS counter, s.v AS value FROM (SELECT * FROM jsonb_each_text((SELECT to_jsonb(b) FROM pg_stat_bgwriter AS b)) UNION ALL SELECT * FROM jsonb_each_text({checkpointer})) AS s(k, v)
$q$, '{checkpointer}',
    CASE WHEN to_regclass('pg_catalog.pg_stat_checkpointer') IS NULL THEN '''{}''::jsonb' ELSE '(SELECT to_jsonb(c) FROM pg_stat_checkpointer AS c)' END));

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', 'WAL 쓰기', $q$
SELECT * FROM pg_stat_wal
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 물리 읽기 상위 20 쿼리', $q$
SELECT queryid, calls, shared_blks_read, pg_size_pretty(shared_blks_read * 8192) AS read_size, round(shared_blks_read::numeric / calls, 1) AS avg_blks, round(mean_exec_time::numeric, 2) AS avg_ms, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query
FROM   pg_stat_statements WHERE shared_blks_read > 0 ORDER BY shared_blks_read DESC LIMIT 20
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2', 'DRILL: 논리 읽기 상위 20 쿼리', $q$
SELECT queryid, calls, shared_blks_hit + shared_blks_read AS logical_blks, round((shared_blks_hit + shared_blks_read)::numeric / calls, 1) AS avg_blks, rows, round(mean_exec_time::numeric, 2) AS avg_ms, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query
FROM   pg_stat_statements WHERE calls > 0 ORDER BY shared_blks_hit + shared_blks_read DESC LIMIT 20
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: I/O 대기 세션', $q$
SELECT pid, datname, backend_type, wait_event, now() - query_start AS running, left(query, 300) AS query FROM pg_stat_activity WHERE wait_event_type = 'IO' ORDER BY query_start
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4', 'DRILL: 테이블별 I/O (상위 20)', $q$
SELECT relid::regclass::text AS table_name, heap_blks_read, idx_blks_read, toast_blks_read, heap_blks_hit, idx_blks_hit FROM pg_statio_user_tables
ORDER  BY coalesce(heap_blks_read, 0) + coalesce(idx_blks_read, 0) + coalesce(toast_blks_read, 0) DESC LIMIT 20
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D5', 'DRILL: WAL 을 많이 만드는 쿼리 (상위 20)', $q$
SELECT queryid, calls, pg_size_pretty(wal_bytes) AS wal, wal_records, wal_fpi, pg_size_pretty(wal_bytes / calls) AS avg_wal, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements WHERE wal_bytes > 0 ORDER BY wal_bytes DESC LIMIT 20
$q$, 'pg_stat_statements');
END;
$$;