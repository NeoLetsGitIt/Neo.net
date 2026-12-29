-- [Monitor] 서버 상태 점검 → log_health_check 저장   (SQL Server: dbo.uspMonCollectHealth)
--   DB_STATE     읽기 전용인 DB, InnoDB 가 아닌 테이블이 있는 DB (장애 때 복구되지 않는다)
--   BACKUP_FULL  마지막 전체 백업. 서버에 기록이 남지 않으므로 usp_maint_backup 이 만든 명령(p_record)으로 받은 것만 안다
--   RESTORE_TEST 마지막 복원 시험 (백업 기록이 있는 DB 만)
--   BACKUP_LOG   binlog 꺼짐 · 자동 정리 안 함
--   SUSPECT_PAGE 서버 오류 로그에 남은 InnoDB 손상 (최근 7일. 오류 로그 표는 5MB 까지만 남는다)
--   CONNECTION   연결 수 / max_connections
--   LONG_XACT    오래 열린 트랜잭션 · 준비된 XA 트랜잭션 (undo 정리를 막는다. 문제 있는 것만)
--   PURGE        정리하지 못한 undo (history list length)
--   REPLICATION  복제 중단 · 지연 (이 서버가 복제 서버일 때, 채널마다)
--   AUTO_INC     AUTO_INCREMENT 소진 (문제 있는 것만)
--   JOB          예약 이벤트: 최근 24시간 실패, 스케줄러 꺼짐
--   MAINT        최근 24시간 유지보수 명령 실패 (이 DB, 문제 있는 것만)
--   severity: 0 정상, 1 주의, 2 위험.  남은 디스크 용량은 SQL 로 알 수 없어 점검하지 않는다 → 운영체제에서 따로 본다.
--   항목 하나를 점검하지 못하면(권한 등) 그 항목을 "점검 실패" 주의로 남기고 나머지는 계속한다. 다른 세션까지 보려면 PROCESS 권한과 performance_schema 의 SELECT 권한이 필요하다.
--   읽기만 한다 (log_health_check 에 쓰는 것 제외). 읽기 전용인 서버에서는 부를 수 없다.
--   인자: NULL = 기본값   오류: CF002 잘못된 인자
DROP PROCEDURE IF EXISTS usp_mon_collect_health;

DELIMITER //
CREATE PROCEDURE usp_mon_collect_health(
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
  DECLARE v_expiry  BIGINT DEFAULT @@session.information_schema_stats_expiry;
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

    -- 0 이면 테이블 통계(AUTO_INCREMENT 포함)를 하루 묵은 캐시가 아니라 지금 값으로 읽는다
    SET SESSION information_schema_stats_expiry = 0;

    SET v_code = 'DB_STATE';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, x.db, x.locked OR x.n > 0,
           CASE WHEN x.locked THEN '읽기 전용 (READ ONLY = 1)' WHEN x.n > 0 THEN CONCAT('InnoDB 가 아닌 테이블 ', x.n, '개 - 장애 때 복구되지 않음') ELSE '접속 가능' END, x.n
    FROM  (SELECT s.SCHEMA_NAME AS db, COALESCE(s.OPTIONS, '') LIKE '%READ ONLY=1%' AS locked,
                  (SELECT COUNT(*) FROM information_schema.TABLES AS t WHERE t.TABLE_SCHEMA = s.SCHEMA_NAME AND t.TABLE_TYPE = 'BASE TABLE' AND t.ENGINE <> 'InnoDB') AS n
           FROM   information_schema.SCHEMATA_EXTENSIONS AS s WHERE s.SCHEMA_NAME NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema')) AS x;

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

    SET v_code = 'SUSPECT_PAGE';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, '(서버 전체)', IF(COUNT(*) > 0, 2, 0),
           IF(COUNT(*) > 0, CONCAT('손상 기록 ', COUNT(*), '건, 마지막 ', DATE_FORMAT(MAX(e.LOGGED), '%Y-%m-%d %H:%i')), '손상 기록 없음'), COUNT(*)
    FROM   performance_schema.error_log AS e
    WHERE  e.LOGGED > NOW() - INTERVAL 7 DAY AND e.PRIO IN ('Error', 'Warning') AND e.SUBSYSTEM = 'InnoDB' AND e.DATA REGEXP 'corrupt|checksum mismatch';

    SET v_code = 'CONNECTION';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, '(서버 전체)', CASE WHEN x.pct >= v_crit THEN 2 WHEN x.pct >= v_warn THEN 1 ELSE 0 END, CONCAT(x.n, ' / ', @@global.max_connections, ' (', x.pct, '%)'), x.pct
    FROM  (SELECT g.VARIABLE_VALUE AS n, ROUND(100 * g.VARIABLE_VALUE / @@global.max_connections, 1) AS pct FROM performance_schema.global_status AS g WHERE g.VARIABLE_NAME = 'Threads_connected') AS x;

    SET v_code = 'LONG_XACT';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code,
           IF(t.trx_mysql_thread_id = 0, CONCAT('준비된 XA 트랜잭션 ', t.trx_id), CONCAT('id ', t.trx_mysql_thread_id, ' / ', COALESCE(p.DB, '-'), ' / ', COALESCE(p.USER, '?'))), 1,
           IF(t.trx_mysql_thread_id = 0, CONCAT(TIMESTAMPDIFF(MINUTE, t.trx_started, NOW()), '분째 XA COMMIT / ROLLBACK 을 기다림 (XA RECOVER)'), CONCAT(TIMESTAMPDIFF(MINUTE, t.trx_started, NOW()), '분째 열림 (', COALESCE(p.COMMAND, '?'), ')')),
           TIMESTAMPDIFF(MINUTE, t.trx_started, NOW())
    FROM   information_schema.INNODB_TRX AS t LEFT JOIN performance_schema.processlist AS p ON p.ID = t.trx_mysql_thread_id
    WHERE  t.trx_mysql_thread_id <> CONNECTION_ID() AND TIMESTAMPDIFF(MINUTE, t.trx_started, NOW()) >= v_xact;

    SET v_code = 'PURGE';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, '(서버 전체)', m.`COUNT` >= 1000000, CONCAT('정리를 기다리는 undo ', m.`COUNT`, '건', IF(m.`COUNT` >= 1000000, ' - 오래 열린 트랜잭션을 확인', '')), m.`COUNT`
    FROM   information_schema.INNODB_METRICS AS m WHERE m.NAME = 'trx_rseg_history_len';

    -- 밀려 있을 때만 지금 적용 중인 트랜잭션이 있다. 그 트랜잭션이 원본에서 커밋된 시각으로 지연을 잰다
    SET v_code = 'REPLICATION';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, x.target, CASE WHEN x.io_state <> 'ON' OR x.sql_state <> 'ON' THEN 2 WHEN x.lag_min >= v_lag THEN 1 ELSE 0 END,
           CASE WHEN x.io_state <> 'ON' OR x.sql_state <> 'ON' THEN CONCAT('복제 멈춤 (받기 ', x.io_state, ', 적용 ', x.sql_state, ')', IF(x.error = '', '', CONCAT(': ', LEFT(x.error, 300)))) ELSE CONCAT('복제 중, 지연 ', x.lag_min, '분') END, x.lag_min
    FROM  (SELECT CONCAT(IF(c.CHANNEL_NAME = '', '(기본 채널)', c.CHANNEL_NAME), ' ← ', c.HOST, ':', c.PORT) AS target, s.SERVICE_STATE AS io_state, a.SERVICE_STATE AS sql_state,
                  CONCAT(s.LAST_ERROR_MESSAGE, COALESCE((SELECT MAX(w.LAST_ERROR_MESSAGE) FROM performance_schema.replication_applier_status_by_worker AS w WHERE w.CHANNEL_NAME = c.CHANNEL_NAME), '')) AS error,
                  COALESCE((SELECT MAX(TIMESTAMPDIFF(MINUTE, w.APPLYING_TRANSACTION_ORIGINAL_COMMIT_TIMESTAMP, NOW(6))) FROM performance_schema.replication_applier_status_by_worker AS w
                            WHERE  w.CHANNEL_NAME = c.CHANNEL_NAME AND w.APPLYING_TRANSACTION <> '' AND w.APPLYING_TRANSACTION_ORIGINAL_COMMIT_TIMESTAMP > '2000-01-01'), 0) AS lag_min
           FROM   performance_schema.replication_connection_configuration AS c
           JOIN   performance_schema.replication_connection_status AS s ON s.CHANNEL_NAME = c.CHANNEL_NAME
           JOIN   performance_schema.replication_applier_status AS a ON a.CHANNEL_NAME = c.CHANNEL_NAME) AS x;

    SET v_code = 'AUTO_INC';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, x.target, IF(x.pct >= 90, 2, 1), CONCAT(x.pct, '% 사용 (', x.column_type, ')'), x.pct
    FROM  (SELECT CONCAT(c.TABLE_SCHEMA, '.', c.TABLE_NAME, '.', c.COLUMN_NAME) AS target, c.COLUMN_TYPE AS column_type,
                  ROUND(100 * t.AUTO_INCREMENT / (CASE c.DATA_TYPE WHEN 'tinyint' THEN 127 WHEN 'smallint' THEN 32767 WHEN 'mediumint' THEN 8388607 WHEN 'int' THEN 2147483647 ELSE 9223372036854775807 END * IF(c.COLUMN_TYPE LIKE '%unsigned%', 2, 1)), 1) AS pct
           FROM   information_schema.COLUMNS AS c JOIN information_schema.TABLES AS t ON t.TABLE_SCHEMA = c.TABLE_SCHEMA AND t.TABLE_NAME = c.TABLE_NAME
           WHERE  c.EXTRA LIKE '%auto_increment%' AND t.AUTO_INCREMENT IS NOT NULL AND c.TABLE_SCHEMA NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema')) AS x
    WHERE  x.pct >= 75;

    -- 이벤트의 성공 · 실패는 표로 남지 않는다. 실패는 오류 로그에 "Event Scheduler: [계정][DB.이벤트] 오류" 로 남는다
    SET v_code = 'JOB';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, x.target, CASE WHEN x.failed > 0 THEN 2 WHEN @@global.event_scheduler <> 'ON' THEN 1 ELSE 0 END,
           CASE WHEN x.failed > 0 THEN CONCAT('최근 24시간 실패 ', x.failed, '건: ', LEFT(x.message, 300)) WHEN @@global.event_scheduler <> 'ON' THEN '이벤트 스케줄러가 꺼져 있어 실행되지 않음 (event_scheduler)'
                ELSE COALESCE(CONCAT('마지막 실행 ', DATE_FORMAT(x.last_executed, '%Y-%m-%d %H:%i')), '실행 기록 없음') END, x.failed
    FROM  (SELECT CONCAT(e.EVENT_SCHEMA, '.', e.EVENT_NAME) AS target, e.LAST_EXECUTED AS last_executed, COUNT(l.LOGGED) AS failed, MAX(SUBSTRING(l.DATA, LOCATE('] ', l.DATA) + 2)) AS message
           FROM   information_schema.EVENTS AS e
           LEFT JOIN performance_schema.error_log AS l ON l.PRIO = 'Error' AND l.LOGGED > NOW() - INTERVAL 1 DAY AND l.DATA LIKE 'Event Scheduler: [%' AND LOCATE(CONCAT('[', e.EVENT_SCHEMA, '.', e.EVENT_NAME, '] '), l.DATA) > 0
           WHERE  e.`STATUS` = 'ENABLED' GROUP BY e.EVENT_SCHEMA, e.EVENT_NAME, e.LAST_EXECUTED) AS x;

    SET v_code = 'MAINT';
    INSERT INTO log_health_check (run_id, check_time, server_name, check_code, target_name, severity, verdict, `value`)
    SELECT v_run_id, v_now, v_server, v_code, CONCAT(m.procedure_name, ' / ', m.database_name), 2, CONCAT('실패 ', COUNT(*), '건: ', LEFT(COALESCE(MAX(m.error_message), ''), 300)), COUNT(*)
    FROM   log_maintenance AS m WHERE m.`status` = 'FAILED' AND m.start_time > v_now - INTERVAL 1 DAY GROUP BY m.procedure_name, m.database_name;

    SET SESSION information_schema_stats_expiry = v_expiry;
  END;

  SELECT h.check_code, h.target_name, h.severity, h.verdict, h.`value`
  FROM   log_health_check AS h WHERE h.run_id = v_run_id
  ORDER  BY h.severity DESC, h.check_code, h.target_name;
END//

DELIMITER ;
