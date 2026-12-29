-- [Maintenance] 복원 시험 명령 만들기   (SQL Server: dbo.uspMaintRestoreTest)
--   DB 마다 기록된 마지막 백업(usp_maint_backup 의 p_record)을 '{DB}_restore_test' 로 복원하고, 개체 수를 백업 때와 비교해 같으면 기록한 뒤 지운다.
--   명령은 모두 MANUAL 이다. 순서대로 cmd 나 bash 에서 실행한다. 원본과 같은 크기의 디스크를 쓴다. 복원한 내용은 binlog 에 남기지 않는다.
--   비밀번호는 명령에 넣지 않는다 (--defaults-extra-file 또는 로그인 경로를 쓴다).   오류: CF002 잘못된 인자
DROP PROCEDURE IF EXISTS usp_maint_restore_test;

DELIMITER //
CREATE PROCEDURE usp_maint_restore_test(
  IN p_databases  VARCHAR(2000),  -- 이름 · LIKE 패턴 · USER_DATABASES · -제외, 쉼표로 나열 (NULL = USER_DATABASES)
  IN p_execute    BOOLEAN
)
BEGIN
  DECLARE v_conn  VARCHAR(300) DEFAULT CONCAT('-h ', @@hostname, ' -P ', @@port, ' -u "', SUBSTRING_INDEX(SESSION_USER(), '@', 1), '" -p');

  CALL usp_maint_database_list(COALESCE(p_databases, 'USER_DATABASES'), FALSE);
  DELETE FROM tmp_maint_database WHERE is_system OR RIGHT(database_name, 13) = '_restore_test';
  IF NOT EXISTS (SELECT 1 FROM tmp_maint_database) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '대상 DB 가 없습니다 (시스템 DB 는 제외).', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_maint_queue_create();
  INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command, is_manual)
  SELECT x.db, IF(s.step = 2, x.file, x.target), ELT(s.step, 'CREATE_DATABASE', 'RESTORE_TEST', 'DROP_DATABASE'),
         CASE WHEN x.problem IS NOT NULL THEN x.problem
              WHEN s.step = 2 THEN CONCAT('복원 → 개체 수 비교 → 기록. 중간에 실패하면 기록하지 않는다', IF(x.events, '. 이벤트가 있는 DB 다: 시험하는 동안 복원된 이벤트도 실행된다 (event_scheduler 를 끄면 막는다)', ''))
              WHEN s.step = 3 THEN '앞 명령이 실패했어도 실행한다' END,
         CASE WHEN x.problem IS NOT NULL THEN NULL
              WHEN s.step = 1 THEN CONCAT('mysqladmin ', v_conn, ' create "', x.target, '"')
              WHEN s.step = 2 THEN CONCAT(ufn_maint_restore_command(x.file, x.target, v_conn, FALSE), ' && mysql ', v_conn, ' -D "', DATABASE(), '" -e "CALL usp_maint_record(''RESTORE_TEST'', ', QUOTE(x.db), ', ', QUOTE(x.file), ')"')
              ELSE CONCAT('mysqladmin ', v_conn, ' --force drop "', x.target, '"') END, x.problem IS NULL
  FROM  (SELECT b.db, b.target, b.file, @@global.event_scheduler = 'ON' AND EXISTS (SELECT 1 FROM information_schema.EVENTS AS e WHERE e.EVENT_SCHEMA = b.db) AS events,
                CASE WHEN b.file IS NULL THEN '백업 기록 없음 - usp_maint_backup 이 만든 명령으로 먼저 백업한다'
                     WHEN CHAR_LENGTH(b.target) > 64 OR b.db REGEXP '["`$%\\\\]' THEN 'DB 이름이 너무 길거나 명령으로 쓸 수 없는 글자가 있음'
                     WHEN EXISTS (SELECT 1 FROM information_schema.SCHEMATA AS i WHERE i.SCHEMA_NAME = b.target) THEN CONCAT(b.target, ' 가 이미 있음 - 지난 시험에서 남은 것이면 지우고 다시 한다') END AS problem
         FROM  (SELECT d.database_name AS db, CONCAT(d.database_name, '_restore_test') AS target,
                       (SELECT m.object_name FROM log_maintenance AS m WHERE m.`action` = 'BACKUP_FULL' AND m.`status` = 'SUCCESS' AND m.database_name = d.database_name ORDER BY m.maintenance_log_id DESC LIMIT 1) AS file
                FROM   tmp_maint_database AS d) AS b) AS x
  JOIN  (SELECT 1 AS step UNION ALL SELECT 2 UNION ALL SELECT 3) AS s ON x.problem IS NULL OR s.step = 2
  ORDER  BY x.db, s.step;
  CALL usp_maint_run_queue('usp_maint_restore_test', p_execute, NULL, NULL);
END//

DELIMITER ;
