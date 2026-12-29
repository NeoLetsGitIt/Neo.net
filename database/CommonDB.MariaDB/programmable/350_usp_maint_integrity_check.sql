DELIMITER //
-- [Maintenance] 무결성 검사 (CHECK TABLE)   (SQL Server: dbo.uspMaintIntegrityCheck / DBCC CHECKDB)
--   p_check_option : MEDIUM(기본) / QUICK / EXTENDED.  고치지는 않는다. 테이블을 전부 읽으므로 한가한 시간에 돌린다.
--   실행하면 테이블마다 결과셋이 하나씩 나온다. 손상이 있어도 오류가 나지 않으므로 Msg_text 가 OK 인지 본다 (status 는 CHECKED).
--   오류: CF002 잘못된 인자
CREATE OR REPLACE PROCEDURE usp_maint_integrity_check(
  IN p_databases           VARCHAR(2000),  -- 이름 · LIKE 패턴 · USER_DATABASES · -제외, 쉼표로 나열 (NULL = 현재 DB)
  IN p_check_option        VARCHAR(10),  -- QUICK / MEDIUM / EXTENDED (NULL = MEDIUM)
  IN p_table_filter        VARCHAR(200),  -- 'db.table' LIKE 패턴 (NULL = 전부)
  IN p_execute             BOOLEAN,
  IN p_time_limit_minutes  INT
)
BEGIN
  DECLARE v_start   DATETIME(3) DEFAULT UTC_TIMESTAMP(3);
  DECLARE v_option  VARCHAR(10) DEFAULT UPPER(COALESCE(p_check_option, 'MEDIUM'));

  IF v_option NOT IN ('QUICK', 'MEDIUM', 'EXTENDED') THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_check_option 은 QUICK / MEDIUM / EXTENDED 입니다.', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_maint_database_list(p_databases, FALSE);
  CALL usp_maint_queue_create();

  INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command, is_manual)
  SELECT t.TABLE_SCHEMA, t.TABLE_NAME, 'CHECK', CONCAT(ROUND((t.DATA_LENGTH + t.INDEX_LENGTH) / 1048576, 1), ' MB'),
         CONCAT('CHECK TABLE `', REPLACE(t.TABLE_SCHEMA, '`', '``'), '`.`', REPLACE(t.TABLE_NAME, '`', '``'), '` ', v_option),
         FALSE
  FROM   information_schema.TABLES AS t
  JOIN   tmp_maint_database AS d ON d.database_name = t.TABLE_SCHEMA
  WHERE  t.TABLE_TYPE = 'BASE TABLE' AND (p_table_filter IS NULL OR CONCAT(t.TABLE_SCHEMA, '.', t.TABLE_NAME) LIKE p_table_filter)
  ORDER  BY t.DATA_LENGTH + t.INDEX_LENGTH DESC, 1, 2;

  CALL usp_maint_run_queue('usp_maint_integrity_check', p_execute, p_time_limit_minutes, v_start);
END//
DELIMITER ;
