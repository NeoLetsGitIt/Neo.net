DELIMITER //
-- [Maintenance] 서버 밖에서 끝난 작업을 log_maintenance 에 남긴다
--   mariadb-dump / mariadb 는 서버에 기록을 남기지 않는다. usp_maint_backup · usp_maint_restore_test 가 만든 명령이 성공했을 때 이어서 부르고,
--   usp_mon_collect_health 가 이 기록으로 마지막 백업과 복원 시험을 점검한다.
--   백업할 때 DB 에 있던 개체 수를 함께 남기고, 복원 시험은 '{DB}_restore_test' 의 개체 수가 그때와 다르면 기록하지 않고 오류를 낸다
--   (덤프 파일이 문장 사이에서 잘리면 mariadb 는 오류 없이 끝난다).   오류: CF002 잘못된 인자, 개체 수가 다름
CREATE OR REPLACE FUNCTION ufn_maint_object_count(p_database_name VARCHAR(64))
RETURNS VARCHAR(200)
READS SQL DATA
BEGIN
  RETURN CONCAT('테이블 ', (SELECT COUNT(*) FROM information_schema.TABLES AS t WHERE t.TABLE_SCHEMA = p_database_name AND t.TABLE_TYPE = 'BASE TABLE'),
                ', 뷰 ', (SELECT COUNT(*) FROM information_schema.TABLES AS t WHERE t.TABLE_SCHEMA = p_database_name AND t.TABLE_TYPE = 'VIEW'),
                ', 프로시저 · 함수 ', (SELECT COUNT(*) FROM information_schema.ROUTINES AS r WHERE r.ROUTINE_SCHEMA = p_database_name),
                ', 트리거 ', (SELECT COUNT(*) FROM information_schema.TRIGGERS AS g WHERE g.TRIGGER_SCHEMA = p_database_name),
                ', 시퀀스 ', (SELECT COUNT(*) FROM information_schema.TABLES AS t WHERE t.TABLE_SCHEMA = p_database_name AND t.TABLE_TYPE = 'SEQUENCE'),
                ', 이벤트 ', (SELECT COUNT(*) FROM information_schema.EVENTS AS e WHERE e.EVENT_SCHEMA = p_database_name));
END//

CREATE OR REPLACE PROCEDURE usp_maint_record(
  IN p_action         VARCHAR(40),   -- BACKUP_FULL / RESTORE_TEST
  IN p_database_name  VARCHAR(64),
  IN p_object_name    VARCHAR(300)   -- 백업 파일 경로
)
BEGIN
  DECLARE v_backup  TEXT;
  DECLARE v_count   VARCHAR(200);
  DECLARE v_error   VARCHAR(128);

  IF p_action IS NULL OR p_action NOT IN ('BACKUP_FULL', 'RESTORE_TEST') OR COALESCE(p_database_name, '') = '' OR COALESCE(p_object_name, '') = '' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_action = BACKUP_FULL/RESTORE_TEST, p_database_name 과 p_object_name 이 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;

  SET v_count = ufn_maint_object_count(IF(p_action = 'RESTORE_TEST', CONCAT(p_database_name, '_restore_test'), p_database_name));
  IF p_action = 'RESTORE_TEST' THEN
    SELECT MAX(m.detail) INTO v_backup FROM log_maintenance AS m
    WHERE  m.maintenance_log_id = (SELECT MAX(x.maintenance_log_id) FROM log_maintenance AS x WHERE x.`action` = 'BACKUP_FULL' AND x.`status` = 'SUCCESS' AND x.database_name = p_database_name AND x.object_name = p_object_name);
    IF v_backup <> v_count THEN
      SET v_error = LEFT(CONCAT('복원한 개체 수가 백업 때와 다름. 백업: ', v_backup, ' / 복원: ', v_count), 128);
      SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = v_error, MYSQL_ERRNO = 50002;
    END IF;
  END IF;

  INSERT INTO log_maintenance (run_id, procedure_name, database_name, object_name, `action`, detail, command, end_time, `status`, login_name)
  VALUES (UUID(), IF(p_action = 'BACKUP_FULL', 'usp_maint_backup', 'usp_maint_restore_test'), p_database_name, p_object_name, p_action, v_count, '(서버 밖에서 실행)', UTC_TIMESTAMP(3), 'SUCCESS', SESSION_USER());
END//
DELIMITER ;
