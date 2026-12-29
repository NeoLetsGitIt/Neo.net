-- [Maintenance] 위험한 설정 교정   (SQL Server: dbo.uspMaintDatabaseOption)
--   SQL Server 의 AUTO_SHRINK / AUTO_CLOSE / PAGE_VERIFY 자리에, 같은 위험을 만드는 설정을 본다. 이미 권장값이면 명령을 만들지 않는다.
--     p_fix_server_settings : 커밋한 데이터를 잃을 수 있는 서버 설정 (innodb_flush_log_at_trx_commit, sync_binlog, innodb_file_per_table, innodb_doublewrite)
--                             SET PERSIST 라 다시 켜도 남는다. 재시작해야 하는 것은 MANUAL
--     p_fix_auto_stats      : 자동 통계 갱신을 꺼 둔 테이블(STATS_AUTO_RECALC = 0) → 기본값
--   인자: NULL = TRUE (p_execute 는 FALSE)   오류: CF002 대상 DB 없음
DROP PROCEDURE IF EXISTS usp_maint_database_option;

DELIMITER //
CREATE PROCEDURE usp_maint_database_option(
  IN p_databases            VARCHAR(2000),  -- 이름 · LIKE 패턴 · USER_DATABASES · -제외, 쉼표로 나열 (NULL = 현재 DB)
  IN p_fix_server_settings  BOOLEAN,  -- 커밋한 데이터를 잃을 수 있는 서버 설정 (NULL = TRUE)
  IN p_fix_auto_stats       BOOLEAN,  -- 자동 통계 갱신을 꺼 둔 테이블 (NULL = TRUE)
  IN p_execute              BOOLEAN
)
BEGIN
  CALL usp_maint_database_list(p_databases, FALSE);
  IF NOT EXISTS (SELECT 1 FROM tmp_maint_database) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '대상 DB 가 없습니다.', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_maint_queue_create();

  IF COALESCE(p_fix_server_settings, TRUE) THEN
    INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command, is_manual)
    SELECT '(서버 전체)', v.name, 'SET_VARIABLE', CONCAT(v.name, ' = ', v.cur, ' → ', v.want, ' (', v.why, ')'),
           IF(v.is_manual, CONCAT('설정 파일 [mysqld] ', v.name, ' = ', v.want, ' 후 재시작'), CONCAT('SET PERSIST ', v.name, ' = ', v.want)), v.is_manual
    FROM  (SELECT 1 AS ord, 'innodb_flush_log_at_trx_commit' AS name, CAST(@@innodb_flush_log_at_trx_commit AS CHAR) AS cur, '1' AS want, '전원이 나가면 최근 커밋을 잃는다' AS why, FALSE AS is_manual
           UNION ALL SELECT 2, 'sync_binlog', IF(@@log_bin, CAST(@@sync_binlog AS CHAR), '1'), '1', '전원이 나가면 binlog 와 데이터가 어긋난다', FALSE
           UNION ALL SELECT 3, 'innodb_file_per_table', IF(@@innodb_file_per_table, '1', '0'), '1', '지운 공간을 돌려받지 못한다', FALSE
           UNION ALL SELECT 4, 'innodb_doublewrite', IF(CAST(@@innodb_doublewrite AS CHAR) IN ('0', 'OFF'), '0', '1'), '1', '쓰다 만 페이지를 복구하지 못한다', TRUE) AS v
    WHERE  v.cur <> v.want
    ORDER  BY v.ord;
  END IF;

  IF COALESCE(p_fix_auto_stats, TRUE) THEN
    INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command)
    SELECT t.TABLE_SCHEMA, t.TABLE_NAME, 'STATS_AUTO_RECALC', 'STATS_AUTO_RECALC = 0 → 기본값',
           CONCAT('ALTER TABLE `', REPLACE(t.TABLE_SCHEMA, '`', '``'), '`.`', REPLACE(t.TABLE_NAME, '`', '``'), '` STATS_AUTO_RECALC = DEFAULT')
    FROM   information_schema.TABLES AS t
    JOIN   tmp_maint_database AS d ON d.database_name = t.TABLE_SCHEMA
    WHERE  t.TABLE_TYPE = 'BASE TABLE' AND LOWER(t.CREATE_OPTIONS) LIKE '%stats_auto_recalc=0%'
    ORDER  BY 1, 2;
  END IF;

  CALL usp_maint_run_queue('usp_maint_database_option', p_execute, NULL, NULL);
END//

DELIMITER ;