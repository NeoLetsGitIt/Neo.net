-- [Maintenance] 이력 정리 — 보존 기간이 지난 로그를 지운다   (SQL Server: dbo.uspMaintCleanupHistory)
--   인자가 NULL 이면 그 항목은 건드리지 않는다. msdb 이력(백업 · Agent · Mail)에 해당하는 것은 pg_cron 의 실행 이력(p_job_history_days)뿐이다.
--   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_maint_cleanup_history(
  p_job_history_days         integer DEFAULT 90,     -- cron.job_run_details (pg_cron 이 있을 때)
  p_maintenance_log_days     integer DEFAULT 180,
  p_error_log_days           integer DEFAULT NULL,
  p_database_log_days        integer DEFAULT NULL,
  p_config_request_log_days  integer DEFAULT NULL,
  p_transfer_data_days       integer DEFAULT NULL,
  p_health_log_days          integer DEFAULT 180,
  p_execute                  boolean DEFAULT false
)
RETURNS TABLE (
  seq integer, database_name text, object_name text, action text, status text,
  duration_ms bigint, detail text, command text, error_message text
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  IF least(p_job_history_days, p_maintenance_log_days, p_error_log_days, p_database_log_days, p_config_request_log_days, p_transfer_data_days, p_health_log_days) < 1 THEN
    RAISE EXCEPTION '보존 일수는 1 이상이어야 합니다 (NULL = 정리 안 함).' USING ERRCODE = 'CF002';
  END IF;

  PERFORM usp_maint_queue_create();

  INSERT INTO tmp_maint_queue (object_name, action, detail, command)
  SELECT v.tbl, v.item,
         format('보존 %s일 / %s 이전 삭제%s', v.days, current_date - v.days, CASE WHEN to_regclass(v.tbl) IS NULL THEN ' / 대상 테이블 없음 - 건너뜀' ELSE '' END),
         CASE WHEN to_regclass(v.tbl) IS NOT NULL THEN format('DELETE FROM %s WHERE %I < %L', v.tbl, v.col, current_date - v.days) END
  FROM  (VALUES (1, 'JOB_HISTORY',        'cron.job_run_details', 'end_time',     p_job_history_days),
                (2, 'LOG_MAINTENANCE',    'log_maintenance',      'start_time',   p_maintenance_log_days),
                (3, 'LOG_ERROR',          'log_error',            'error_time',   p_error_log_days),
                (4, 'LOG_DATABASE',       'log_database',         'post_time',    p_database_log_days),
                (5, 'LOG_CONFIG_REQUEST', 'log_config_request',   'requested_at', p_config_request_log_days),
                (6, 'TRANSFER_DATA',      'transfer_data',        'registered',   p_transfer_data_days),
                (7, 'LOG_HEALTH',         'log_health_check',     'check_time',   p_health_log_days)) AS v(ord, item, tbl, col, days)
  WHERE  v.days IS NOT NULL
  ORDER  BY v.ord;

  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_maint_cleanup_history', p_execute);
END;
$$;