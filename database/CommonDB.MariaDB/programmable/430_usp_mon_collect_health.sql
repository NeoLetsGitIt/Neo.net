DELIMITER //
-- [Monitor] 서버 상태 점검 → log_health_check 저장   (SQL Server: dbo.uspMonCollectHealth)
--   DB_STATE     InnoDB 가 아닌 테이블이 있는 DB (장애 때 복구되지 않는다)
--   BACKUP_FULL  마지막 전체 백업. 서버에 기록이 남지 않으므로 usp_maint_backup 이 만든 명령(p_record)으로 받은 것만 안다
--   RESTORE_TEST 마지막 복원 시험 (백업 기록이 있는 DB 만)
--   BACKUP_LOG   binlog 꺼짐 · 자동 정리 안 함
--   CONNECTION   연결 수 / max_connections
--   LONG_XACT    오래 열린 트랜잭션 · 준비된 XA 트랜잭션 (undo 정리를 막는다. 문제 있는 것만)
--   PURGE        정리하지 못한 undo (history list length)
--   REPLICATION  복제 중단 · 지연 (이 서버가 복제 서버일 때)
--   AUTO_INC     AUTO_INCREMENT 소진 (문제 있는 것만)
--   JOB          예약 이벤트: 스케줄러 꺼짐, 마지막 실행 시각
--   MAINT        최근 24시간 유지보수 명령 실패 (이 DB, 문제 있는 것만)
--   severity: 0 정상, 1 주의, 2 위험.  남은 디스크 용량, 손상 기록, 이벤트의 실패는 SQL 로 알 수 없어 점검하지 않는다 → 운영체제와 서버의 오류 로그 파일에서 따로 본다.
--   항목 하나를 점검하지 못하면(권한 등) 그 항목을 "점검 실패" 주의로 남기고 나머지는 계속한다. 다른 세션까지 보려면 PROCESS 권한이 필요하다.
--   읽기만 한다 (log_health_check 에 쓰는 것 제외). 읽기 전용인 서버에서는 부를 수 없다.
--   인자: NULL = 기본값   오류: CF002 잘못된 인자
CREATE OR REPLACE PROCEDURE usp_mon_collect_health(
  IN p_connection_warn_pct  DECIMAL(5,2),  -- NULL = 80
  IN p_connection_crit_pct  DECIMAL(5,2),  -- NULL = 95
  IN p_long_xact_minutes    INT,           -- 이보다 오래 열린 트랜잭션이면 주의 (NULL = 60)
  IN p_replica_lag_minutes  INT,           -- 복제가 이보다 늦으면 주의 (NULL = 5)
  IN p_full_backup_hours    INT,           -- 마지막 전체 백업이 이보다 오래됐으면 위험 (NULL = 168)
  IN p_restore_test_days    INT            -- 마지막 복원 시험이 이보다 오래됐으면 주의 (NULL = 90)
)
BEGIN
  DECLARE v_run_id  CHAR(36) DEFAULT UUID();
  DECLARE v_now     DATETIME(3) DEFAULT UTC_TIMESTAMP(3);
  DECLARE v_server  VARCHAR(300) DEFAULT CONCAT(@@hostname, ':', @@port);
  DECLARE v_warn    DECIMAL(5,2) DEFAULT COALESCE(p_connection_warn_pct, 80);
  DECLARE v_crit    DECIMAL(5,2) DEFAULT COALESCE(p_connection_crit_pct, 95);
  DECLARE v_xact    INT DEFAULT COALESCE(p_long_xact_minutes, 60);
  DECLARE v_lag     INT DEFAULT COALESCE(p_replica_lag_minutes, 5);
  DECLARE v_backup  INT DEFAULT COALESCE(p_full_backup_hours, 168);
  DECLARE v_test    INT DEFAULT COALESCE(p_restore_test_days, 90);

  IF v_warn <= 0 OR v_warn > v_crit OR v_xact < 1 OR v_lag < 1 OR v_backup < 1 OR v_test < 1 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '인자가 잘못되었습니다. p_connection_warn_pct <= p_connection_crit_pct, 나머지는 1 이상이어야 합니다.', MYSQL_ERRNO = 50002;
  END IF;

  BEGIN
    DECLARE v_code   VARCHAR(20);
    DECLARE v_error  TEXT;
    DECLARE CONTINUE HANDLER FOR SQLEXCEPTION
    BEGIN
      GET DIAGNOSTICS CONDITION 1 v_error = MESSAGE_TEXT;
      INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict)
      VALUES (v_run_id, v_now, v_server, v_code, '(점검 실패)', 1, CONCAT('점검하지 못함: ', v_error));
    END;

    SET v_code = 'DB_STATE';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, x.db, x.n > 0, IF(x.n > 0, CONCAT('장애 때 복구되지 않는 엔진의 테이블 ', x.n, '개 (MyISAM 등)'), '접속 가능'), x.n
    FROM  (SELECT s.SCHEMA_NAME AS db, COUNT(t.TABLE_NAME) AS n
           FROM   information_schema.SCHEMATA AS s LEFT JOIN information_schema.TABLES AS t ON t.TABLE_SCHEMA = s.SCHEMA_NAME AND t.TABLE_TYPE = 'BASE TABLE' AND t.ENGINE <> 'InnoDB'
           WHERE  s.SCHEMA_NAME NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema') GROUP BY s.SCHEMA_NAME) AS x;

    SET v_code = 'BACKUP_FULL';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, x.db, CASE WHEN x.at IS NULL THEN 1 WHEN x.hours > v_backup THEN 2 ELSE 0 END,
           COALESCE(CONCAT('마지막 전체 백업 ', DATE_FORMAT(x.at, '%Y-%m-%d %H:%i'), ' (UTC)'), '전체 백업 기록 없음 (usp_maint_backup 이 만든 명령으로 받은 것만 기록됨)'), x.hours
    FROM  (SELECT s.SCHEMA_NAME AS db, MAX(m.end_time) AS at, TIMESTAMPDIFF(HOUR, MAX(m.end_time), v_now) AS hours
           FROM   information_schema.SCHEMATA AS s LEFT JOIN log_maintenance AS m ON m.database_name = s.SCHEMA_NAME AND m.`action` = 'BACKUP_FULL' AND m.`status` = 'SUCCESS'
           WHERE  s.SCHEMA_NAME NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema') AND RIGHT(s.SCHEMA_NAME, 13) <> '_restore_test' GROUP BY s.SCHEMA_NAME) AS x;

    SET v_code = 'RESTORE_TEST';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, x.db, x.days IS NULL OR x.days > v_test, COALESCE(CONCAT('마지막 복원 시험 ', DATE_FORMAT(x.at, '%Y-%m-%d %H:%i'), ' (UTC)'), '백업으로 복원해 본 적이 없음'), x.days
    FROM  (SELECT m.database_name AS db, MAX(IF(m.`action` = 'RESTORE_TEST', m.end_time, NULL)) AS at, TIMESTAMPDIFF(DAY, MAX(IF(m.`action` = 'RESTORE_TEST', m.end_time, NULL)), v_now) AS days
           FROM   log_maintenance AS m JOIN information_schema.SCHEMATA AS s ON s.SCHEMA_NAME = m.database_name
           WHERE  m.`action` IN ('BACKUP_FULL', 'RESTORE_TEST') AND m.`status` = 'SUCCESS' GROUP BY m.database_name) AS x;

    SET v_code = 'BACKUP_LOG';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict)
    SELECT v_run_id, v_now, v_server, v_code, '(서버 전체)', NOT @@log_bin OR @@global.binlog_expire_logs_seconds = 0,
           CASE WHEN NOT @@log_bin THEN 'binlog 가 꺼져 있음 - 특정 시점으로 복원할 수 없음'
                WHEN @@global.binlog_expire_logs_seconds = 0 THEN 'binlog 를 자동으로 지우지 않음 (binlog_expire_logs_seconds = 0) - 디스크가 찰 수 있음'
                ELSE CONCAT('binlog 켜짐, ', ROUND(@@global.binlog_expire_logs_seconds / 86400, 1), '일 보관') END;

    SET v_code = 'CONNECTION';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, '(서버 전체)', CASE WHEN x.pct >= v_crit THEN 2 WHEN x.pct >= v_warn THEN 1 ELSE 0 END, CONCAT(x.n, ' / ', @@global.max_connections, ' (', x.pct, '%)'), x.pct
    FROM  (SELECT g.VARIABLE_VALUE AS n, ROUND(100 * g.VARIABLE_VALUE / @@global.max_connections, 1) AS pct FROM information_schema.GLOBAL_STATUS AS g WHERE g.VARIABLE_NAME = 'Threads_connected') AS x;

    SET v_code = 'LONG_XACT';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code,
           IF(t.trx_mysql_thread_id = 0, CONCAT('준비된 XA 트랜잭션 ', t.trx_id), CONCAT('id ', t.trx_mysql_thread_id, ' / ', COALESCE(p.DB, '-'), ' / ', COALESCE(p.USER, '?'))), 1,
           IF(t.trx_mysql_thread_id = 0, CONCAT(TIMESTAMPDIFF(MINUTE, t.trx_started, NOW()), '분째 XA COMMIT / ROLLBACK 을 기다림 (XA RECOVER)'), CONCAT(TIMESTAMPDIFF(MINUTE, t.trx_started, NOW()), '분째 열림 (', COALESCE(p.COMMAND, '?'), ')')),
           TIMESTAMPDIFF(MINUTE, t.trx_started, NOW())
    FROM   information_schema.INNODB_TRX AS t LEFT JOIN information_schema.PROCESSLIST AS p ON p.ID = t.trx_mysql_thread_id
    WHERE  t.trx_mysql_thread_id <> CONNECTION_ID() AND TIMESTAMPDIFF(MINUTE, t.trx_started, NOW()) >= v_xact;

    SET v_code = 'PURGE';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, '(서버 전체)', x.n >= 1000000, CONCAT('정리를 기다리는 undo ', x.n, '건', IF(x.n >= 1000000, ' - 오래 열린 트랜잭션을 확인', '')), x.n
    FROM  (SELECT CAST(g.VARIABLE_VALUE AS UNSIGNED) AS n FROM information_schema.GLOBAL_STATUS AS g WHERE g.VARIABLE_NAME = 'Innodb_history_list_length') AS x;

    -- 복제 상태를 표로 주는 것은 performance_schema 뿐인데 기본이 꺼져 있다 → 복제 스레드로 판단한다 (받기 Slave_IO, 적용 Slave_SQL. 적용이 밀려 있으면 TIME 이 지연 초).
    -- 둘 다 멈추면 스레드가 없다 → 최근 7일에 돌고 있던 기록(value 가 있는 행)이 있으면 멈춘 것으로 본다. 일부러 없앤 것이면 7일 뒤 사라진다
    SET v_code = 'REPLICATION';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, '(서버 전체)', CASE WHEN x.io_n <> x.sql_n OR x.io_n = 0 OR x.lost > 0 THEN 2 WHEN x.lag_min >= v_lag THEN 1 ELSE 0 END,
           CASE WHEN x.io_n <> x.sql_n OR x.io_n = 0 THEN CONCAT('복제 멈춤 (받기 스레드 ', x.io_n, ', 적용 스레드 ', x.sql_n, ') - SHOW ALL SLAVES STATUS 로 오류를 확인')
                WHEN x.lost > 0 THEN '원본에 연결하지 못하고 있음 - SHOW ALL SLAVES STATUS 로 오류를 확인' ELSE CONCAT('복제 중, 지연 ', x.lag_min, '분') END,
           IF(x.io_n = 0 AND x.sql_n = 0, NULL, x.lag_min)
    FROM  (SELECT COALESCE(SUM(p.COMMAND = 'Slave_IO'), 0) AS io_n, COALESCE(SUM(p.COMMAND = 'Slave_SQL'), 0) AS sql_n, COALESCE(SUM(p.COMMAND = 'Slave_IO' AND (p.STATE LIKE 'Connecting%' OR p.STATE LIKE '%reconnect%')), 0) AS lost,
                  COALESCE(MAX(IF(p.COMMAND = 'Slave_SQL' AND p.STATE NOT LIKE '%has read all relay log%' AND p.TIME > 0, p.TIME, 0)), 0) DIV 60 AS lag_min
           FROM   information_schema.PROCESSLIST AS p) AS x
    WHERE  x.io_n + x.sql_n > 0
    OR     EXISTS (SELECT 1 FROM log_health_check AS h WHERE h.check_code = 'REPLICATION' AND h.server_name = v_server AND h.`value` IS NOT NULL AND h.check_time > v_now - INTERVAL 7 DAY);

    SET v_code = 'AUTO_INC';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, x.target, IF(x.pct >= 90, 2, 1), CONCAT(x.pct, '% 사용 (', x.column_type, ')'), x.pct
    FROM  (SELECT CONCAT(c.TABLE_SCHEMA, '.', c.TABLE_NAME, '.', c.COLUMN_NAME) AS target, c.COLUMN_TYPE AS column_type,
                  ROUND(100 * t.AUTO_INCREMENT / (CASE c.DATA_TYPE WHEN 'tinyint' THEN 127 WHEN 'smallint' THEN 32767 WHEN 'mediumint' THEN 8388607 WHEN 'int' THEN 2147483647 ELSE 9223372036854775807 END * IF(c.COLUMN_TYPE LIKE '%unsigned%', 2, 1)), 1) AS pct
           FROM   information_schema.COLUMNS AS c JOIN information_schema.TABLES AS t ON t.TABLE_SCHEMA = c.TABLE_SCHEMA AND t.TABLE_NAME = c.TABLE_NAME
           WHERE  c.EXTRA LIKE '%auto_increment%' AND t.AUTO_INCREMENT IS NOT NULL AND c.TABLE_SCHEMA NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema')) AS x
    WHERE  x.pct >= 75;

    -- 실패한 이벤트는 서버의 오류 로그 파일에만 남아 SQL 로 알 수 없다
    SET v_code = 'JOB';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict)
    SELECT v_run_id, v_now, v_server, v_code, CONCAT(e.EVENT_SCHEMA, '.', e.EVENT_NAME), @@global.event_scheduler <> 'ON',
           IF(@@global.event_scheduler <> 'ON', '이벤트 스케줄러가 꺼져 있어 실행되지 않음 (event_scheduler)', COALESCE(CONCAT('마지막 실행 ', DATE_FORMAT(e.LAST_EXECUTED, '%Y-%m-%d %H:%i'), ' (성공했는지는 오류 로그 파일에서 확인)'), '실행 기록 없음'))
    FROM   information_schema.EVENTS AS e WHERE e.STATUS = 'ENABLED';

    SET v_code = 'MAINT';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, CONCAT(m.procedure_name, ' / ', m.database_name), 2, CONCAT('실패 ', COUNT(*), '건: ', LEFT(COALESCE(MAX(m.error_message), ''), 300)), COUNT(*)
    FROM   log_maintenance AS m WHERE m.`status` = 'FAILED' AND m.start_time > v_now - INTERVAL 1 DAY GROUP BY m.procedure_name, m.database_name;

  END;

  SELECT h.check_code, h.target_name, h.severity, h.verdict, h.`value`
  FROM   log_health_check AS h WHERE h.run_id = v_run_id
  ORDER  BY h.severity DESC, h.check_code, h.target_name;
END//
DELIMITER ;
