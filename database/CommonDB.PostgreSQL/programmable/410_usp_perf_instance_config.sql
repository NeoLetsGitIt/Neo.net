-- [Performance] 01 인스턴스 기초 체력 / 구성   (SQL Server: dbo.uspPerfInstanceConfig)
--   "설정이 워크로드에 맞는가" 를 본다. 부하를 주지 않는다.
--   [A] 개요 [B] 주요 설정 [C] DB 옵션 [D] 테이블스페이스 [E] 임시 공간 설정 [F] 기본값에서 바꾼 설정 [G] 배경 작업자
--   [D1] 위험 설정 판정 [D2] 메모리 모델 / 확장 [D3] 재시작 대기 · 설정 파일 오류
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_instance_config(
  p_section  text DEFAULT NULL
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', '인스턴스 개요', $q$
SELECT version() AS version, pg_postmaster_start_time() AS started, now() - pg_postmaster_start_time() AS uptime,
       pg_is_in_recovery() AS is_standby, current_setting('data_checksums') AS data_checksums, current_setting('max_connections')::int AS max_connections,
       (SELECT count(*) FROM pg_stat_activity WHERE backend_type = 'client backend') AS connections,
       (SELECT pg_size_pretty(sum(pg_database_size(oid))) FROM pg_database WHERE has_database_privilege(oid, 'CONNECT')) AS total_size
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', '주요 서버 설정', $q$
SELECT name, setting, unit, boot_val AS default_value, source
FROM   pg_settings
WHERE  name IN ('shared_buffers', 'effective_cache_size', 'work_mem', 'maintenance_work_mem', 'max_connections', 'max_worker_processes', 'max_parallel_workers',
                'max_parallel_workers_per_gather', 'random_page_cost', 'effective_io_concurrency', 'wal_level', 'max_wal_size', 'min_wal_size', 'checkpoint_timeout',
                'synchronous_commit', 'autovacuum_max_workers', 'autovacuum_vacuum_cost_limit', 'default_statistics_target', 'jit', 'track_io_timing', 'shared_preload_libraries')
ORDER  BY name
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', 'DB 옵션', $q$
SELECT d.datname, pg_encoding_to_char(d.encoding) AS encoding, d.datcollate, d.datconnlimit, d.datallowconn, d.datistemplate,
       (SELECT array_agg(c) FROM pg_db_role_setting AS s, unnest(s.setconfig) AS c WHERE s.setdatabase = d.oid AND s.setrole = 0) AS db_settings
FROM   pg_database AS d
ORDER  BY (d.datname = current_database()) DESC, d.datname
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D', '테이블스페이스', $q$
SELECT spcname, coalesce(nullif(pg_tablespace_location(oid), ''), current_setting('data_directory', true)) AS location, pg_size_pretty(pg_tablespace_size(oid)) AS size, spcoptions
FROM   pg_tablespace ORDER BY pg_tablespace_size(oid) DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', '임시 공간 설정', $q$
SELECT name, setting, unit FROM pg_settings WHERE name IN ('temp_tablespaces', 'temp_buffers', 'temp_file_limit', 'work_mem', 'hash_mem_multiplier', 'log_temp_files') ORDER BY name
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'F', '기본값에서 바꾼 설정', $q$
SELECT name, setting, unit, boot_val AS default_value, source, sourcefile, sourceline
FROM   pg_settings WHERE source NOT IN ('default', 'override', 'client', 'session') AND setting IS DISTINCT FROM boot_val ORDER BY name
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'G', '배경 작업자', $q$
SELECT backend_type, count(*) AS cnt, count(*) FILTER (WHERE state = 'active') AS active FROM pg_stat_activity GROUP BY backend_type ORDER BY cnt DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 위험 설정 판정 (행이 나오면 검토 대상)', $q$
SELECT v.name, current_setting(v.name) AS setting, v.reason
FROM  (VALUES ('fsync', current_setting('fsync') = 'off', '장애 때 DB 가 깨질 수 있음 → on'),
              ('full_page_writes', current_setting('full_page_writes') = 'off', '장애 때 페이지가 깨질 수 있음 → on'),
              ('autovacuum', current_setting('autovacuum') = 'off', '죽은 행과 트랜잭션 ID 가 쌓임 → on'),
              ('track_counts', current_setting('track_counts') = 'off', 'autovacuum 이 동작하지 않음 → on'),
              ('synchronous_commit', current_setting('synchronous_commit') = 'off', '장애 때 최근 커밋을 잃을 수 있음'),
              ('shared_buffers', (SELECT setting::bigint * 8 / 1024 <= 128 FROM pg_settings WHERE name = 'shared_buffers'), '기본값(128MB) 이하 - 보통 메모리의 25%'),
              ('max_connections', current_setting('max_connections')::int > 500, '연결이 많음 - 커넥션 풀러(pgbouncer) 검토'),
              ('random_page_cost', current_setting('random_page_cost')::numeric >= 4, 'SSD 면 1.1 권장 (인덱스를 덜 쓰게 됨)'),
              ('track_io_timing', current_setting('track_io_timing') = 'off', 'I/O 시간이 기록되지 않아 usp_perf_io 의 시간이 0'),
              ('idle_in_transaction_session_timeout', current_setting('idle_in_transaction_session_timeout') = '0', '열린 채 노는 트랜잭션이 vacuum 을 막음'),
              ('max_wal_size', (SELECT setting::bigint <= 1024 FROM pg_settings WHERE name = 'max_wal_size'), '쓰기가 많으면 체크포인트가 잦아짐')) AS v(name, bad, reason)
WHERE  v.bad
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2-1', 'DRILL: 메모리 모델', $q$
SELECT name, setting, unit FROM pg_settings WHERE name IN ('huge_pages', 'huge_pages_status', 'shared_memory_type', 'dynamic_shared_memory_type', 'shared_memory_size') ORDER BY name
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2-2', 'DRILL: 설치된 확장', $q$
SELECT e.extname, e.extversion, a.default_version AS available_version FROM pg_extension AS e LEFT JOIN pg_available_extensions AS a ON a.name = e.extname ORDER BY e.extname
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3-1', 'DRILL: 재시작해야 적용되는 설정', $q$
SELECT name, setting, unit, sourcefile FROM pg_settings WHERE pending_restart
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3-2', 'DRILL: 설정 파일 오류', $q$
SELECT sourcefile, sourceline, name, setting, error FROM pg_file_settings WHERE error IS NOT NULL
$q$);
END;
$$;