-- [Maintenance] WAL(트랜잭션 로그) 정리   (SQL Server: dbo.uspMaintLogFile)
--   PostgreSQL 은 필요 없는 WAL 을 체크포인트 때 스스로 지운다. WAL 이 p_target_size_mb * (1 + p_growth_margin_pct/100) 를 넘으면
--     (1) 끊긴 복제 슬롯처럼 WAL 삭제를 막는 원인을 보여주고 (슬롯 삭제는 복제를 끊으므로 MANUAL)
--     (2) CHECKPOINT 를 실행한다.  max_wal_size 보다 작게 줄지는 않는다.
--   pg_ls_waldir 를 쓰므로 슈퍼유저 또는 pg_monitor 권한이 필요하다.  오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_maint_log_file(
  p_target_size_mb     integer DEFAULT 1024,
  p_growth_margin_pct  integer DEFAULT 20,
  p_execute            boolean DEFAULT false
)
RETURNS TABLE (
  seq integer, database_name text, object_name text, action text, status text,
  duration_ms bigint, detail text, command text, error_message text
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_bytes  numeric := (SELECT coalesce(sum(w.size), 0) FROM pg_ls_waldir() AS w);
  v_info   text;
BEGIN
  IF p_target_size_mb IS NULL OR p_target_size_mb < 1 OR p_growth_margin_pct IS NULL OR p_growth_margin_pct < 0 THEN
    RAISE EXCEPTION 'p_target_size_mb >= 1, p_growth_margin_pct >= 0 이어야 합니다.' USING ERRCODE = 'CF002';
  END IF;

  PERFORM usp_maint_queue_create();
  v_info := format('WAL %s / 목표 %s MB / max_wal_size %s / wal_keep_size %s', pg_size_pretty(v_bytes), p_target_size_mb,
                   current_setting('max_wal_size'), current_setting('wal_keep_size'));

  IF v_bytes <= p_target_size_mb * 1048576.0 * (1 + p_growth_margin_pct / 100.0) THEN
    INSERT INTO tmp_maint_queue (database_name, object_name, action, detail) VALUES ('(서버 전체)', 'pg_wal', 'CHECKPOINT', v_info || ' / 목표 이내');
  ELSE
    INSERT INTO tmp_maint_queue (database_name, object_name, action, detail, command, manual)
    SELECT coalesce(s.database, '(서버 전체)'), s.slot_name, 'DROP_SLOT',
           format('끊긴 복제 슬롯이 WAL %s 를 붙잡고 있음 - 더 쓰지 않는 슬롯일 때만 삭제',
                  pg_size_pretty(pg_wal_lsn_diff(CASE WHEN pg_is_in_recovery() THEN pg_last_wal_replay_lsn() ELSE pg_current_wal_lsn() END, s.restart_lsn))),
           format('SELECT pg_drop_replication_slot(%L)', s.slot_name), true
    FROM   pg_replication_slots AS s
    WHERE  NOT s.active AND s.restart_lsn IS NOT NULL
    ORDER  BY s.restart_lsn;

    INSERT INTO tmp_maint_queue (database_name, object_name, action, detail, command)
    VALUES ('(서버 전체)', 'pg_wal', 'CHECKPOINT', v_info, 'CHECKPOINT');
  END IF;

  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_maint_log_file', p_execute);
END;
$$;