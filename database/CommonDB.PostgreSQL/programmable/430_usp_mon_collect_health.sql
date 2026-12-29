-- [Monitor] 서버 상태 점검 → log_health_check 저장   (SQL Server: dbo.uspMonCollectHealth)
--   DB_STATE     손상된 DB, 접속이 막힌 DB
--   XID          트랜잭션 ID · 멀티트랜잭션 ID 소진 (100% 가 되면 쓰기가 멈춘다)
--   BACKUP_FULL  마지막 전체 백업. pg_dump 는 서버에 기록을 남기지 않으므로 usp_maint_backup 이 만든 명령(p_record)으로 받은 것만 안다
--   RESTORE_TEST 마지막 복원 시험 (백업 기록이 있는 DB 만)
--   BACKUP_LOG   WAL 보관(archive) 실패 · 꺼짐
--   SUSPECT_PAGE 데이터 체크섬 오류
--   CONNECTION   연결 수 / max_connections
--   LONG_XACT    오래 열린 트랜잭션 · 준비된 트랜잭션 (VACUUM 을 막는다. 문제 있는 것만)
--   REPL_SLOT    WAL 을 붙잡는 복제 슬롯 (디스크가 찬다)
--   REPLICATION  복제 지연
--   SEQUENCE     시퀀스 소진 (이 DB, 문제 있는 것만)
--   JOB          pg_cron 작업의 마지막 실행 (pg_cron 이 설치된 DB 에서만)
--   MAINT        최근 24시간 유지보수 명령 실패 (이 DB, 문제 있는 것만)
--   severity: 0 정상, 1 주의, 2 위험.  남은 디스크 용량은 SQL 로 알 수 없어 점검하지 않는다 → 운영체제에서 따로 본다.
--   항목 하나를 점검하지 못하면(권한 등) 그 항목을 "점검 실패" 주의로 남기고 나머지는 계속한다. 다른 세션 · 슬롯까지 보려면 pg_monitor 역할이 필요하다.
--   읽기만 한다 (log_health_check 에 쓰는 것 제외). 읽기 전용인 대기 서버에서는 부를 수 없다.   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_mon_collect_health(
  p_connection_warn_pct  numeric DEFAULT 80,
  p_connection_crit_pct  numeric DEFAULT 95,
  p_long_xact_minutes    integer DEFAULT 60,    -- 이보다 오래 열린 트랜잭션이면 주의
  p_slot_retained_gb     numeric DEFAULT 10,    -- 슬롯이 붙잡은 WAL 이 이보다 많으면 주의
  p_replica_lag_minutes  integer DEFAULT 5,     -- 복제가 이보다 늦으면 주의
  p_full_backup_hours    integer DEFAULT 168,   -- 마지막 전체 백업이 이보다 오래됐으면 위험
  p_restore_test_days    integer DEFAULT 90     -- 마지막 복원 시험이 이보다 오래됐으면 주의
)
RETURNS TABLE (check_code text, target_name text, severity smallint, verdict text, value numeric)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_run_id  uuid := gen_random_uuid();
  v_now     timestamptz := clock_timestamp();
  v_server  text := coalesce(nullif(current_setting('cluster_name'), ''), host(inet_server_addr()), 'local') || ':' || current_setting('port');
  c         record;
BEGIN
  IF p_connection_warn_pct IS NULL OR p_connection_crit_pct IS NULL OR p_connection_warn_pct > p_connection_crit_pct
     OR coalesce(p_long_xact_minutes, 0) < 1 OR coalesce(p_slot_retained_gb, 0) <= 0 OR coalesce(p_replica_lag_minutes, 0) < 1
     OR coalesce(p_full_backup_hours, 0) < 1 OR coalesce(p_restore_test_days, 0) < 1 THEN
    RAISE EXCEPTION '인자가 잘못되었습니다. p_connection_warn_pct <= p_connection_crit_pct, 나머지는 0 보다 커야 합니다.' USING ERRCODE = 'CF002';
  END IF;

  -- 조회마다 (대상, 심각도, 판정, 값). $1 = 연결 주의 %, $2 = 연결 위험 %, $3 = 트랜잭션 분, $4 = 슬롯 GB, $5 = 복제 지연 분, $6 = 전체 백업 시간, $7 = 복원 시험 일
  FOR c IN SELECT * FROM (VALUES
    ('DB_STATE', $q$
      SELECT d.datname::text, CASE WHEN d.datconnlimit = -2 THEN 2 WHEN NOT d.datallowconn AND NOT d.datistemplate THEN 1 ELSE 0 END,
             CASE WHEN d.datconnlimit = -2 THEN '손상된 DB (DROP DATABASE 가 중간에 끊김) - 지워야 함' WHEN NOT d.datallowconn AND NOT d.datistemplate THEN '접속이 막혀 있음 (ALLOW_CONNECTIONS = false)' ELSE '접속 가능' END,
             NULL::numeric
      FROM   pg_database AS d WHERE d.datname <> 'template0'
    $q$),
    -- 2^31 이 끝. autovacuum 은 autovacuum_freeze_max_age(기본 2억) 부터 강제로 돌므로 그 1.5배를 넘으면 못 따라가는 것이다
    ('XID', $q$
      SELECT x.datname, CASE WHEN x.pct >= 50 THEN 2 WHEN x.behind THEN 1 ELSE 0 END,
             format('%s%% 사용%s', x.pct, CASE WHEN x.pct >= 50 THEN ' - VACUUM FREEZE 필요' WHEN x.behind THEN ' - autovacuum 이 따라가지 못함' ELSE '' END), x.pct
      FROM  (SELECT d.datname::text AS datname, round(100.0 * greatest(age(d.datfrozenxid), mxid_age(d.datminmxid)) / 2147483648, 1) AS pct,
                    age(d.datfrozenxid) > 1.5 * current_setting('autovacuum_freeze_max_age')::bigint
                    OR mxid_age(d.datminmxid) > 1.5 * current_setting('autovacuum_multixact_freeze_max_age')::bigint AS behind
             FROM   pg_database AS d) AS x
    $q$),
    ('BACKUP_FULL', $q$
      SELECT d.database_name, CASE WHEN b.at IS NULL THEN 1 WHEN x.hours > $6 THEN 2 ELSE 0 END,
             coalesce('마지막 전체 백업 ' || to_char(b.at, 'YYYY-MM-DD HH24:MI'), '전체 백업 기록 없음 (usp_maint_backup 이 만든 명령으로 받은 것만 기록됨)'), x.hours
      FROM   usp_maint_database_list('USER_DATABASES') AS d
      LEFT JOIN LATERAL (SELECT max(m.end_time) AS at FROM log_maintenance AS m WHERE m.action = 'BACKUP_FULL' AND m.status = 'SUCCESS' AND m.database_name = d.database_name) AS b ON true
      CROSS JOIN LATERAL (SELECT floor(extract(epoch FROM clock_timestamp() - b.at) / 3600) AS hours) AS x
      WHERE  d.database_name NOT LIKE '%\_restore\_test'
    $q$),
    ('RESTORE_TEST', $q$
      SELECT d.database_name, CASE WHEN x.days IS NULL OR x.days > $7 THEN 1 ELSE 0 END,
             coalesce('마지막 복원 시험 ' || to_char(b.tested, 'YYYY-MM-DD HH24:MI'), '백업으로 복원해 본 적이 없음'), x.days
      FROM   usp_maint_database_list('USER_DATABASES') AS d
      JOIN   (SELECT m.database_name, max(m.end_time) FILTER (WHERE m.action = 'RESTORE_TEST') AS tested FROM log_maintenance AS m
              WHERE  m.action IN ('BACKUP_FULL', 'RESTORE_TEST') AND m.status = 'SUCCESS' GROUP BY m.database_name) AS b ON b.database_name = d.database_name
      CROSS JOIN LATERAL (SELECT floor(extract(epoch FROM clock_timestamp() - b.tested) / 86400) AS days) AS x
    $q$),
    ('BACKUP_LOG', $q$
      SELECT '(서버 전체)', CASE WHEN current_setting('archive_mode') = 'off' THEN 1 WHEN a.last_failed_time > coalesce(a.last_archived_time, '-infinity') THEN 2 WHEN a.last_archived_time IS NULL THEN 1 ELSE 0 END,
             CASE WHEN current_setting('archive_mode') = 'off' THEN 'WAL 보관이 꺼져 있음 (archive_mode = off) - 특정 시점으로 복원할 수 없음'
                  WHEN a.last_failed_time > coalesce(a.last_archived_time, '-infinity') THEN format('WAL 보관 실패 %s (누적 %s회) - 보관될 때까지 WAL 이 쌓임', to_char(a.last_failed_time, 'YYYY-MM-DD HH24:MI'), a.failed_count)
                  ELSE coalesce('마지막 WAL 보관 ' || to_char(a.last_archived_time, 'YYYY-MM-DD HH24:MI'), 'WAL 보관 기록 없음') END,
             NULL::numeric
      FROM   pg_stat_archiver AS a
    $q$),
    ('SUSPECT_PAGE', $q$
      SELECT coalesce(s.datname::text, '(공유 객체)'), 2, format('체크섬 오류 %s건, 마지막 %s', s.checksum_failures, to_char(s.checksum_last_failure, 'YYYY-MM-DD HH24:MI')), s.checksum_failures::numeric
      FROM   pg_stat_database AS s WHERE s.checksum_failures > 0
      UNION ALL
      SELECT '(서버 전체)', 0, CASE WHEN current_setting('data_checksums') = 'on' THEN '체크섬 오류 없음' ELSE '데이터 체크섬이 꺼져 있어 손상을 알아챌 수 없음 (pg_checksums --enable)' END, NULL
      WHERE  NOT EXISTS (SELECT 1 FROM pg_stat_database AS s WHERE s.checksum_failures > 0)
    $q$),
    ('CONNECTION', $q$
      SELECT '(서버 전체)', CASE WHEN x.pct >= $2 THEN 2 WHEN x.pct >= $1 THEN 1 ELSE 0 END, format('%s / %s (%s%%)', x.n, x.max, x.pct), x.pct
      FROM  (SELECT count(*) AS n, current_setting('max_connections') AS max, round(100.0 * count(*) / current_setting('max_connections')::integer, 1) AS pct
             FROM   pg_stat_activity AS a WHERE a.backend_type = 'client backend') AS x
    $q$),
    ('LONG_XACT', $q$
      SELECT format('pid %s / %s / %s', a.pid, a.datname, a.usename), 1, format('%s분째 열림 (%s)', x.minutes, a.state), x.minutes
      FROM   pg_stat_activity AS a CROSS JOIN LATERAL (SELECT floor(extract(epoch FROM clock_timestamp() - a.xact_start) / 60) AS minutes) AS x
      WHERE  a.backend_type = 'client backend' AND a.pid <> pg_backend_pid() AND x.minutes >= $3
      UNION ALL
      SELECT format('준비된 트랜잭션 %s / %s', p.gid, p.database), 1, format('%s분째 COMMIT / ROLLBACK PREPARED 를 기다림', x.minutes), x.minutes
      FROM   pg_prepared_xacts AS p CROSS JOIN LATERAL (SELECT floor(extract(epoch FROM clock_timestamp() - p.prepared) / 60) AS minutes) AS x
      WHERE  x.minutes >= $3
    $q$),
    ('REPL_SLOT', $q$
      SELECT s.slot_name::text, CASE WHEN s.wal_status IN ('lost', 'unreserved') THEN 2 WHEN x.gb >= $4 THEN 1 ELSE 0 END,
             CASE WHEN s.wal_status = 'lost' THEN '필요한 WAL 이 지워져 다시 만들어야 함' ELSE format('%s, 붙잡은 WAL %s GB', CASE WHEN s.active THEN '연결됨' ELSE '끊김' END, coalesce(x.gb, 0)) END, x.gb
      FROM   pg_replication_slots AS s
      CROSS JOIN LATERAL (SELECT round(pg_wal_lsn_diff(CASE WHEN pg_is_in_recovery() THEN pg_last_wal_replay_lsn() ELSE pg_current_wal_lsn() END, s.restart_lsn) / 1073741824, 2) AS gb) AS x
    $q$),
    ('REPLICATION', $q$
      SELECT format('%s (%s)', r.application_name, coalesce(host(r.client_addr), 'local')), CASE WHEN x.minutes >= $5 THEN 1 ELSE 0 END,
             format('%s, 지연 %s분', r.state, coalesce(x.minutes, 0)), x.minutes
      FROM   pg_stat_replication AS r CROSS JOIN LATERAL (SELECT floor(extract(epoch FROM r.replay_lag) / 60) AS minutes) AS x
    $q$),
    ('SEQUENCE', $q$
      SELECT format('%s / %I.%I', current_database(), s.schemaname, s.sequencename), CASE WHEN x.pct >= 90 THEN 2 ELSE 1 END, format('%s%% 사용', x.pct), x.pct
      FROM   pg_sequences AS s CROSS JOIN LATERAL (SELECT round(100.0 * s.last_value / nullif(s.max_value, 0), 1) AS pct) AS x
      WHERE  NOT s.cycle AND s.increment_by > 0 AND x.pct >= 75
    $q$),
    ('JOB', $q$
      SELECT format('%s: %s', j.jobid, left(j.command, 100)), CASE WHEN r.status = 'failed' THEN 2 ELSE 0 END,
             CASE WHEN r.status = 'failed' THEN '실패: ' || left(coalesce(r.return_message, ''), 300) ELSE coalesce(r.status, '실행 기록 없음') END, NULL::numeric
      FROM   cron.job AS j LEFT JOIN LATERAL (SELECT d.status, d.return_message FROM cron.job_run_details AS d WHERE d.jobid = j.jobid ORDER BY d.runid DESC LIMIT 1) AS r ON true
      WHERE  j.active
    $q$),
    ('MAINT', $q$
      SELECT m.procedure_name || ' / ' || m.database_name, 2, format('실패 %s건: %s', count(*), left(max(m.error_message), 300)), count(*)::numeric
      FROM   log_maintenance AS m WHERE m.status = 'FAILED' AND m.start_time > clock_timestamp() - interval '24 hours' GROUP BY m.procedure_name, m.database_name
    $q$)) AS v(code, query)
  LOOP
    CONTINUE WHEN c.code = 'JOB' AND to_regclass('cron.job') IS NULL;
    BEGIN
      EXECUTE format('INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, value)
                      SELECT %L, %L, %L, %L, q.* FROM (%s) AS q', v_run_id, v_now, v_server, c.code, c.query)
      USING  p_connection_warn_pct, p_connection_crit_pct, p_long_xact_minutes, p_slot_retained_gb, p_replica_lag_minutes, p_full_backup_hours, p_restore_test_days;
    EXCEPTION WHEN OTHERS THEN
      INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict)
      VALUES (v_run_id, v_now, v_server, c.code, '(점검 실패)', 1, '점검하지 못함: ' || SQLERRM);
    END;
  END LOOP;

  RETURN QUERY
  SELECT h.check_code::text, h.target_name, h.severity, h.verdict, h.value
  FROM   log_health_check AS h WHERE h.run_id = v_run_id
  ORDER  BY h.severity DESC, h.check_code, h.target_name;
END;
$$;

/* TEST CODE
SELECT * FROM usp_mon_collect_health();
SELECT * FROM log_health_check WHERE severity > 0 ORDER BY health_check_id DESC;
*/
