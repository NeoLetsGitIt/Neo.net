-- [Maintenance] 다른 이름의 DB 로 복원   (SQL Server: dbo.uspMaintRestore)
--   복원 SQL 이 없다. 서버 밖에서 실행할 명령(mysqladmin create / mysql)을 만들어 MANUAL 로 돌려준다. 순서대로 cmd 나 bash 에서 실행한다.
--   ★ 원본을 덮어쓰지 않는다. 대상 DB 가 이미 있으면 거절하고, --one-database 로 덤프 안의 USE 가 가리키는 다른 DB 에는 쓰지 않는다
--     (mysqldump --databases 로 받은 파일은 그래서 아무것도 복원되지 않는다. 그 옵션 없이 다시 받는다).
--   특정 시점 복원: 복원한 뒤 mysqlbinlog 로 뽑은 문장을 이어서 적용한다. 다른 이름으로 하려면 --rewrite-db 를 쓴다. 명령은 만들지 않는다.
--   비밀번호는 명령에 넣지 않는다 (--defaults-extra-file 또는 로그인 경로를 쓴다).   오류: CF002 잘못된 인자
DROP FUNCTION IF EXISTS ufn_maint_restore_command;
DROP PROCEDURE IF EXISTS usp_maint_restore;

DELIMITER //
CREATE FUNCTION ufn_maint_restore_command(p_file VARCHAR(300), p_target VARCHAR(64), p_conn VARCHAR(300), p_binlog BOOLEAN)
RETURNS TEXT
READS SQL DATA
BEGIN
  DECLARE v_mysql VARCHAR(600) DEFAULT CONCAT('mysql ', p_conn, IF(p_binlog OR NOT @@log_bin, '', ' --init-command="SET SESSION sql_log_bin = 0"'), ' --one-database "', p_target, '"');
  RETURN IF(p_file LIKE '%.gz', CONCAT('gzip -t "', p_file, '" && gzip -dc "', p_file, '" | ', v_mysql), CONCAT(v_mysql, ' < "', p_file, '"'));
END//

CREATE PROCEDURE usp_maint_restore(
  IN p_dump_file        VARCHAR(300),  -- 백업 파일 (.sql 또는 .sql.gz). 명령을 실행하는 컴퓨터의 경로
  IN p_target_database  VARCHAR(64),   -- 새로 만들 DB 이름
  IN p_execute          BOOLEAN
)
BEGIN
  DECLARE v_file    VARCHAR(300) DEFAULT REPLACE(TRIM(COALESCE(p_dump_file, '')), '\\', '/');
  DECLARE v_target  VARCHAR(64) DEFAULT TRIM(COALESCE(p_target_database, ''));
  DECLARE v_conn    VARCHAR(300) DEFAULT CONCAT('-h ', @@hostname, ' -P ', @@port, ' -u "', SUBSTRING_INDEX(SESSION_USER(), '@', 1), '" -p');

  IF v_file = '' OR v_target = '' OR v_file REGEXP '["`$%\r\n]' OR v_target REGEXP '["`$%\\\\\r\n]' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_dump_file 과 p_target_database(따옴표 · $ · % 없이) 가 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;
  IF EXISTS (SELECT 1 FROM information_schema.SCHEMATA AS s WHERE s.SCHEMA_NAME = v_target) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '대상 DB 가 이미 있습니다. 덮어쓰지 않습니다.', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_maint_queue_create();
  INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command, is_manual) VALUES
    (v_target, v_target, 'CREATE_DATABASE', '서버의 기본 문자셋으로 만든다. 원본이 다르면 ALTER DATABASE 로 맞춘다', CONCAT('mysqladmin ', v_conn, ' create "', v_target, '"'), TRUE),
    (v_target, v_file, 'RESTORE', '첫 오류에서 멈춘다. 실패하면 대상 DB 를 지우고 다시 한다. 덤프에 이벤트가 있고 event_scheduler 가 켜져 있으면 복원한 DB 에서도 실행된다', ufn_maint_restore_command(v_file, v_target, v_conn, TRUE), TRUE);
  CALL usp_maint_run_queue('usp_maint_restore', p_execute, NULL, NULL);
END//

DELIMITER ;
