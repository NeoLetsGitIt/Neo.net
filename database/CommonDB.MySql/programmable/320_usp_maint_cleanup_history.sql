-- [Maintenance] 이력 정리 — 보존 기간이 지난 로그를 지운다   (SQL Server: dbo.uspMaintCleanupHistory)
--   일수가 NULL 이면 그 항목은 건드리지 않는다. 서버가 작업 · 백업 이력을 남기지 않으므로 이 DB 의 로그 표만 다룬다.
--   예: CALL usp_maint_cleanup_history(180, NULL, NULL, NULL, 180, TRUE);   오류: CF002 잘못된 인자
DROP PROCEDURE IF EXISTS usp_maint_cleanup_history;

DELIMITER //
CREATE PROCEDURE usp_maint_cleanup_history(
  IN p_maintenance_log_days     INT,       -- log_maintenance 보존 일수 (NULL = 정리 안 함. 아래도 같다)
  IN p_error_log_days           INT,
  IN p_config_request_log_days  INT,
  IN p_transfer_data_days       INT,
  IN p_health_log_days          INT,       -- log_health_check 보존 일수
  IN p_execute                  BOOLEAN
)
BEGIN
  IF COALESCE(p_maintenance_log_days, 1) < 1 OR COALESCE(p_error_log_days, 1) < 1 OR COALESCE(p_config_request_log_days, 1) < 1 OR COALESCE(p_transfer_data_days, 1) < 1 OR COALESCE(p_health_log_days, 1) < 1 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '보존 일수는 1 이상이어야 합니다 (NULL = 정리 안 함).', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_maint_queue_create();

  INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command)
  SELECT DATABASE(), v.tbl, UPPER(v.tbl), CONCAT('보존 ', v.days, '일 / ', UTC_DATE() - INTERVAL v.days DAY, ' 이전 삭제 (UTC)'),
         CONCAT('DELETE FROM `', REPLACE(DATABASE(), '`', '``'), '`.', v.tbl, ' WHERE ', v.col, ' < ''', UTC_DATE() - INTERVAL v.days DAY, '''')
  FROM  (SELECT 1 AS ord, 'log_maintenance' AS tbl, 'start_time' AS col, p_maintenance_log_days AS days
         UNION ALL SELECT 2, 'log_error', 'error_time', p_error_log_days
         UNION ALL SELECT 3, 'log_config_request', 'requested_at', p_config_request_log_days
         UNION ALL SELECT 4, 'transfer_data', 'registered', p_transfer_data_days
         UNION ALL SELECT 5, 'log_health_check', 'check_time', p_health_log_days) AS v
  WHERE  v.days IS NOT NULL
  ORDER  BY v.ord;

  CALL usp_maint_run_queue('usp_maint_cleanup_history', p_execute, NULL, NULL);
END//

DELIMITER ;