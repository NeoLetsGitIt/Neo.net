-- [Maintenance] binlog 정리   (SQL Server: dbo.uspMaintLogFile)
--   redo log 는 크기가 정해져 있어 줄일 것이 없다. 쌓이는 것은 binlog 이므로 p_keep_days 일보다 오래된 파일을 지운다.
--   복제 서버가 아직 읽지 않은 파일은 서버가 지우지 않지만, 끊겨 있는 복제 서버는 보호하지 못한다 → 먼저 확인한다.
--   MySQL 은 프로시저 안에서 PURGE 를 실행할 수 없어 MANUAL 이다. 자동으로 지우려면 binlog_expire_logs_seconds 를 쓴다.
--   인자: p_keep_days NULL = 7   오류: CF002 잘못된 인자
DROP PROCEDURE IF EXISTS usp_maint_log_file;

DELIMITER //
CREATE PROCEDURE usp_maint_log_file(
  IN p_keep_days  INT,     -- 이보다 오래된 binlog 를 지운다 (NULL = 7)
  IN p_execute    BOOLEAN
)
BEGIN
  DECLARE v_before  DATETIME DEFAULT NOW() - INTERVAL COALESCE(p_keep_days, 7) DAY;

  IF p_keep_days < 1 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_keep_days 는 1 이상이어야 합니다.', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_maint_queue_create();
  INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command, is_manual)
  VALUES ('(서버 전체)', 'binlog', 'PURGE_BINLOG',
          IF(@@log_bin, CONCAT(COALESCE(p_keep_days, 7), '일보다 오래된 binlog 삭제 / binlog_expire_logs_seconds = ', @@binlog_expire_logs_seconds), 'log_bin = OFF - 지울 binlog 가 없음'),
          IF(@@log_bin, CONCAT('PURGE BINARY LOGS BEFORE ''', v_before, ''''), NULL),
          TRUE);
  CALL usp_maint_run_queue('usp_maint_log_file', p_execute, NULL, NULL);
END//

DELIMITER ;