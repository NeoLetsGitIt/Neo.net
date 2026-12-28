-- [Performance] 90 구간 스냅샷 델타   (SQL Server: dbo.uspPerfSnapshotDelta)
--   누적치가 아니라 "지금 이 N초 구간" 의 성능. 두 번 찍어 차이만 보여준다. p_sample_seconds 동안 이 세션이 기다린다 (잠금은 걸지 않음).
--   [1] 처리량 [2] 대기 표본 (0.2초마다) [3] I/O [4] 함수 [5] 쿼리 [6] 테이블 활동 [7] 요약 판정
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_snapshot_delta(
  p_section  text DEFAULT NULL,
  p_sample_seconds  integer DEFAULT 10   -- 측정 구간 (1~3600 초)
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_until  timestamptz;
  v_pss    boolean := EXISTS (SELECT 1 FROM pg_extension WHERE extname = 'pg_stat_statements') AND current_setting('shared_preload_libraries') LIKE '%pg_stat_statements%';
  v_pass   integer;
BEGIN
  IF p_sample_seconds IS NULL OR p_sample_seconds NOT BETWEEN 1 AND 3600 THEN
    RAISE EXCEPTION 'p_sample_seconds 는 1~3600 입니다.' USING ERRCODE = 'CF002';
  END IF;

  CREATE TEMP TABLE IF NOT EXISTS tmp_perf_wait (kind text, event text) ON COMMIT DELETE ROWS;
  CREATE TEMP TABLE IF NOT EXISTS tmp_perf_snap (pass integer, grp text, name text, k text, v numeric) ON COMMIT DELETE ROWS;
  DELETE FROM tmp_perf_wait;
  DELETE FROM tmp_perf_snap;

  FOR v_pass IN 1..2 LOOP
    PERFORM pg_stat_clear_snapshot();
    INSERT INTO tmp_perf_snap
    SELECT v_pass, 'db', '', j.key, j.value::numeric FROM pg_stat_database AS d, jsonb_each_text(to_jsonb(d) - 'datid' - 'datname' - 'stats_reset' - 'checksum_last_failure') AS j WHERE d.datname = current_database() AND j.value IS NOT NULL
    UNION ALL SELECT v_pass, 'io', i.backend_type || ' / ' || i.object || ' / ' || i.context, j.key, j.value::numeric FROM pg_stat_io AS i, jsonb_each_text(jsonb_build_object('reads', i.reads, 'writes', i.writes, 'extends', i.extends, 'read_ms', i.read_time, 'write_ms', i.write_time)) AS j WHERE j.value IS NOT NULL
    UNION ALL SELECT v_pass, 'fn', f.funcid::regprocedure::text, j.key, j.value::numeric FROM pg_stat_user_functions AS f, jsonb_each_text(jsonb_build_object('calls', f.calls, 'total_ms', f.total_time, 'self_ms', f.self_time)) AS j
    UNION ALL SELECT v_pass, 'tb', t.relid::regclass::text, j.key, j.value::numeric FROM pg_stat_user_tables AS t, jsonb_each_text(jsonb_build_object('seq_scan', t.seq_scan, 'idx_scan', t.idx_scan, 'ins', t.n_tup_ins, 'upd', t.n_tup_upd, 'del', t.n_tup_del)) AS j WHERE j.value IS NOT NULL;
    IF v_pss THEN
      EXECUTE 'INSERT INTO tmp_perf_snap SELECT $1, ''q'', s.queryid::text, j.key, sum(j.value::numeric) FROM pg_stat_statements AS s, jsonb_each_text(jsonb_build_object(''calls'', s.calls, ''exec_ms'', s.total_exec_time, ''rows'', s.rows, ''blks'', s.shared_blks_hit + s.shared_blks_read)) AS j GROUP BY 1, 2, 3, 4' USING v_pass;
    END IF;

    IF v_pass = 1 THEN
      v_until := clock_timestamp() + make_interval(secs => p_sample_seconds);
      WHILE clock_timestamp() < v_until LOOP
        PERFORM pg_stat_clear_snapshot();
        INSERT INTO tmp_perf_wait
        SELECT coalesce(a.wait_event_type, 'CPU'), coalesce(a.wait_event, 'CPU') FROM pg_stat_activity AS a WHERE a.pid <> pg_backend_pid() AND a.state = 'active';
        PERFORM pg_sleep(least(0.2, greatest(0, extract(epoch FROM v_until - clock_timestamp()))));
      END LOOP;
    END IF;
  END LOOP;

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '1', '처리량 (이 DB, 초당)', $q$
SELECT b.k AS counter, round(b.v - a.v, 1) AS delta, round((b.v - a.v) / ($1)[1]::integer, 2) AS per_sec FROM tmp_perf_snap AS a JOIN tmp_perf_snap AS b ON b.pass = 2 AND b.grp = 'db' AND b.k = a.k WHERE a.pass = 1 AND a.grp = 'db' AND b.v <> a.v ORDER BY 1
$q$, NULL, ARRAY[p_sample_seconds::text]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '2', '대기 TOP 20 (평균 세션 수)', $q$
SELECT kind, event, count(*) AS samples, round(count(*) * 0.2 / ($1)[1]::integer, 2) AS avg_sessions FROM tmp_perf_wait GROUP BY 1, 2 ORDER BY 3 DESC LIMIT 20
$q$, NULL, ARRAY[p_sample_seconds::text]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '3', 'I/O', $q$
SELECT b.name, sum(b.v - a.v) FILTER (WHERE b.k = 'reads') AS reads, sum(b.v - a.v) FILTER (WHERE b.k = 'writes') AS writes, sum(b.v - a.v) FILTER (WHERE b.k = 'extends') AS extends, round(sum(b.v - a.v) FILTER (WHERE b.k = 'read_ms'), 1) AS read_ms, round(sum(b.v - a.v) FILTER (WHERE b.k = 'write_ms'), 1) AS write_ms
FROM   tmp_perf_snap AS a JOIN tmp_perf_snap AS b ON b.pass = 2 AND b.grp = 'io' AND b.name = a.name AND b.k = a.k WHERE a.pass = 1 AND a.grp = 'io' GROUP BY 1 HAVING sum(b.v - a.v) > 0 ORDER BY 1
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '4', '함수 실행', $q$
SELECT b.name AS function, sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'calls') AS calls, round(sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'total_ms'), 1) AS total_ms, round(sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'self_ms'), 1) AS self_ms
FROM   tmp_perf_snap AS b LEFT JOIN tmp_perf_snap AS a ON a.pass = 1 AND a.grp = 'fn' AND a.name = b.name AND a.k = b.k WHERE b.pass = 2 AND b.grp = 'fn' GROUP BY 1 HAVING sum(b.v - coalesce(a.v, 0)) > 0 ORDER BY 3 DESC LIMIT 20
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '5', '상위 쿼리 (실행 시간 순 20)', $q$
SELECT x.queryid, x.calls, round(x.exec_ms, 1) AS exec_ms, round(x.exec_ms / nullif(x.calls, 0), 3) AS avg_ms, x.rows, x.blks, (SELECT left(regexp_replace(s.query, '\s+', ' ', 'g'), 300) FROM pg_stat_statements AS s WHERE s.queryid::text = x.queryid LIMIT 1) AS query
FROM  (SELECT b.name AS queryid, sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'calls') AS calls, sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'exec_ms') AS exec_ms, sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'rows') AS rows, sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'blks') AS blks
       FROM tmp_perf_snap AS b LEFT JOIN tmp_perf_snap AS a ON a.pass = 1 AND a.grp = 'q' AND a.name = b.name AND a.k = b.k WHERE b.pass = 2 AND b.grp = 'q' GROUP BY 1) AS x WHERE x.calls > 0 ORDER BY x.exec_ms DESC LIMIT 20
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '6', '테이블 활동', $q$
SELECT b.name AS table_name, sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'seq_scan') AS seq_scan, sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'idx_scan') AS idx_scan, sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'ins') AS ins, sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'upd') AS upd, sum(b.v - coalesce(a.v, 0)) FILTER (WHERE b.k = 'del') AS del
FROM   tmp_perf_snap AS b LEFT JOIN tmp_perf_snap AS a ON a.pass = 1 AND a.grp = 'tb' AND a.name = b.name AND a.k = b.k WHERE b.pass = 2 AND b.grp = 'tb' GROUP BY 1 HAVING sum(b.v - coalesce(a.v, 0)) > 0 ORDER BY sum(b.v - coalesce(a.v, 0)) DESC LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, '7', '요약 판정', $q$
SELECT ($1)[1]::integer AS sample_sec, round(x.active, 2) AS avg_active, round(x.cpu, 2) AS avg_on_cpu, round(x.lock, 2) AS avg_lock_wait, round(x.io, 2) AS avg_io_wait,
       CASE WHEN x.active = 0 THEN '활동 없음' WHEN x.lock > 0.3 * x.active THEN '!! 잠금 대기가 큼 → usp_perf_locking' WHEN x.io > 0.3 * x.active THEN '!! I/O 대기가 큼 → usp_perf_io' WHEN x.cpu > 0.7 * x.active THEN 'CPU 위주 → usp_perf_cpu' ELSE 'OK' END AS verdict
FROM  (SELECT count(*) * 0.2 / ($1)[1]::integer AS active, count(*) FILTER (WHERE kind = 'CPU') * 0.2 / ($1)[1]::integer AS cpu, count(*) FILTER (WHERE kind = 'Lock') * 0.2 / ($1)[1]::integer AS lock, count(*) FILTER (WHERE kind = 'IO') * 0.2 / ($1)[1]::integer AS io FROM tmp_perf_wait) AS x
$q$, NULL, ARRAY[p_sample_seconds::text]);
END;
$$;
