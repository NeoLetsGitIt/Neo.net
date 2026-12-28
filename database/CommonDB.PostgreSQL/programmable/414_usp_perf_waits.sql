-- [Performance] 05 대기 통계   (SQL Server: dbo.uspPerfWaits)
--   PostgreSQL 에는 누적 대기 통계가 없다. [A] 는 지금의 대기, [B] 는 p_sample_seconds 동안 pg_stat_activity 를 0.2초마다 찍어 모은다
--   (그동안 이 세션이 기다린다). [B] 를 빼려면 p_section 으로 고른다.
--   대기 → 다음 함수:  CPU → usp_perf_cpu,  IO → usp_perf_io,  Lock → usp_perf_locking,  LWLock:WAL* / IO:WAL* → usp_perf_transaction_log,
--   LWLock:Buffer* → usp_perf_index,  Client → usp_perf_session
--   [A] 현재 대기 [B] 구간 표본 [C] 대기 중인 세션 [D] 앱 · 호스트별 대기
--   [D1] 특정 대기를 겪는 세션 [D2] 대기 종류 요약 [D3] 함수 실행 중 세션의 대기 [D4] 대기 해석 사전
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_waits(
  p_section  text DEFAULT NULL,
  p_sample_seconds  integer DEFAULT 5,   -- [B] 표본 길이 (1~3600 초)
  p_target_wait  text DEFAULT NULL,   -- [D1] wait_event. NULL = 지금 가장 많은 대기
  p_proc_filter  text DEFAULT NULL   -- [D3] 함수 이름이 들어간 문장만 (LIKE 패턴)
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_until  timestamptz;
BEGIN
  IF p_sample_seconds IS NULL OR p_sample_seconds NOT BETWEEN 1 AND 3600 THEN
    RAISE EXCEPTION 'p_sample_seconds 는 1~3600 입니다.' USING ERRCODE = 'CF002';
  END IF;

  CREATE TEMP TABLE IF NOT EXISTS tmp_perf_wait (kind text, event text) ON COMMIT DELETE ROWS;
  DELETE FROM tmp_perf_wait;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    v_until := clock_timestamp() + make_interval(secs => p_sample_seconds);
    WHILE clock_timestamp() < v_until LOOP
      PERFORM pg_stat_clear_snapshot();
      INSERT INTO tmp_perf_wait
      SELECT coalesce(a.wait_event_type, 'CPU'), coalesce(a.wait_event, 'CPU')
      FROM   pg_stat_activity AS a
      WHERE  a.pid <> pg_backend_pid() AND (a.state = 'active' OR a.backend_type NOT IN ('client backend', 'parallel worker'))
      AND    NOT EXISTS (SELECT 1 FROM ufn_perf_ignored_wait_types() AS i WHERE i.wait_event_type = a.wait_event_type AND i.wait_event IN ('*', a.wait_event))
      AND   (a.wait_event IS NOT NULL OR a.state = 'active');
      PERFORM pg_sleep(0.2);
    END LOOP;
  END IF;

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', '현재 대기 (무해한 대기 제외)', $q$
SELECT a.wait_event_type, a.wait_event, count(*) AS sessions FROM pg_stat_activity AS a
WHERE  a.wait_event IS NOT NULL AND a.pid <> pg_backend_pid()
AND    NOT EXISTS (SELECT 1 FROM ufn_perf_ignored_wait_types() AS i WHERE i.wait_event_type = a.wait_event_type AND i.wait_event IN ('*', a.wait_event))
GROUP  BY 1, 2 ORDER BY 3 DESC LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', '구간 표본 (평균 세션 수)', $q$
SELECT kind, event, count(*) AS samples, round(count(*) * 0.2 / ($1)[1]::integer, 2) AS avg_sessions, round(100.0 * count(*) / sum(count(*)) OVER (), 1) AS pct FROM tmp_perf_wait GROUP BY 1, 2 ORDER BY 3 DESC LIMIT 25
$q$, NULL, ARRAY[p_sample_seconds::text, p_target_wait, p_proc_filter]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', '대기 중인 세션', $q$
SELECT pid, datname, usename, wait_event_type, wait_event, state, now() - query_start AS running, pg_blocking_pids(pid) AS blocked_by, left(query, 300) AS query
FROM   pg_stat_activity WHERE state = 'active' AND wait_event IS NOT NULL AND pid <> pg_backend_pid() ORDER BY query_start
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D', '앱 · 호스트별 대기', $q$
SELECT application_name, client_addr, coalesce(wait_event_type, 'CPU') AS wait, count(*) AS sessions FROM pg_stat_activity WHERE state = 'active' AND pid <> pg_backend_pid() GROUP BY 1, 2, 3 ORDER BY 4 DESC LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 특정 대기를 겪는 세션', $q$
SELECT pid, datname, wait_event_type, wait_event, now() - query_start AS running, left(query, 500) AS query FROM pg_stat_activity
WHERE  wait_event = coalesce(($1)[2], (SELECT a.wait_event FROM pg_stat_activity AS a WHERE a.state = 'active' AND a.wait_event IS NOT NULL AND a.pid <> pg_backend_pid() GROUP BY 1 ORDER BY count(*) DESC LIMIT 1))
ORDER  BY query_start
$q$, NULL, ARRAY[p_sample_seconds::text, p_target_wait, p_proc_filter]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2', 'DRILL: 대기 종류 요약', $q$
SELECT coalesce(wait_event_type, 'CPU') AS wait_event_type, count(*) AS sessions FROM pg_stat_activity WHERE pid <> pg_backend_pid() AND (state = 'active' OR wait_event_type NOT IN ('Activity', 'Client')) GROUP BY 1 ORDER BY 2 DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: 함수 실행 중 세션의 대기', $q$
SELECT a.pid, p.proname, coalesce(a.wait_event_type || ':' || a.wait_event, 'CPU') AS wait, now() - a.query_start AS running, left(a.query, 300) AS query
FROM   pg_stat_activity AS a JOIN pg_proc AS p ON p.pronamespace NOT IN ('pg_catalog'::regnamespace, 'information_schema'::regnamespace) AND a.query ~* ('\m' || regexp_replace(p.proname, '([^[:alnum:]_])', '\\\1', 'g') || '\s*\(')
WHERE  a.state = 'active' AND a.pid <> pg_backend_pid() AND (($1)[3]::text IS NULL OR p.proname LIKE ($1)[3]) ORDER BY a.query_start
$q$, NULL, ARRAY[p_sample_seconds::text, p_target_wait, p_proc_filter]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4', 'DRILL: 대기 해석 사전', $q$
SELECT * FROM (VALUES ('Lock', '다른 트랜잭션의 잠금을 기다림', 'usp_perf_locking'), ('LWLock', '서버 내부 자료구조 경합', 'usp_perf_waits [A] 로 이름 확인'), ('IO', '디스크 읽기 · 쓰기', 'usp_perf_io'),
              ('Client', '앱이 결과를 받아가거나 보내기를 기다림', 'usp_perf_session'), ('IPC', '다른 서버 프로세스(병렬 작업자, 복제)를 기다림', 'usp_perf_cpu [D3]'), ('BufferPin', '다른 세션이 쓰는 버퍼를 기다림', 'usp_perf_locking [D5]'),
              ('Timeout', '정해진 시간 동안 쉼 (vacuum 지연 등)', '-'), ('Activity', '배경 프로세스가 할 일을 기다림 (무해)', '-')) AS v(wait_event_type, meaning, next_step)
$q$);
END;
$$;