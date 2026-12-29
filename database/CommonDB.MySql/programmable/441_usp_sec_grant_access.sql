-- [Security] 계정에 최소 권한 주기   (SQL Server: dbo.uspSecGrantAccess)
--   p_role = 'READER'   : 역할 dba_reader — 진단(usp_perf_*)과 이 DB 의 점검 · 유지보수 · 오류 기록 읽기.
--                         사용자 테이블의 데이터는 볼 수 없다. 단, 실행 중인 쿼리의 문장과 그 안의 값은 보인다.
--   p_role = 'OPERATOR' : 역할 dba_operator — READER + 상태 점검, 백업 · 복원 명령 만들기, 테이블 정리, 통계 갱신, 무결성 검사, binlog · 문장 통계 정리.
--   이 DB 의 프로시저는 만든 계정(관리자)의 권한으로 돈다. 그래서 DB 전체가 아니라 필요한 프로시저에만 EXECUTE 를 준다. 주지 않는 것:
--     usp_maint_run_queue · usp_maint_queue_create (아무 SQL 이나 관리자로 실행할 수 있게 됨), usp_maint_cleanup_history (기록 삭제), usp_maint_database_option (서버 설정), usp_sec_* (계정 정보)
--   계정은 미리 만들어 둔다. 다시 실행해도 같다. 회수는 REVOKE 'dba_reader'@'%' FROM ….
--   배포하면 프로시저를 지우고 다시 만들어 EXECUTE 가 사라진다 → 배포의 마지막(449)에 usp_sec_refresh_roles 가 다시 준다.
--   오류: CF002 잘못된 인자
DROP PROCEDURE IF EXISTS usp_sec_refresh_roles;
DROP PROCEDURE IF EXISTS usp_sec_grant_access;

DELIMITER //
CREATE PROCEDURE usp_sec_refresh_roles()
BEGIN
  -- 이미 있는 역할(dba_reader · dba_operator)에 이 DB 의 권한을 준다. 역할이 없으면 아무것도 하지 않는다
  DECLARE v_done  BOOLEAN DEFAULT FALSE;
  DECLARE v_sql   TEXT;
  DECLARE c CURSOR FOR
    SELECT CONCAT('GRANT ', x.perm, ' `', REPLACE(DATABASE(), '`', '``'), '`.`', x.name, '` TO ''', x.role, '''@''%''')
    FROM  (SELECT IF(r.ROUTINE_NAME LIKE 'usp\_perf\_%' OR r.ROUTINE_NAME = 'usp_describe_procedure', 'dba_reader', 'dba_operator') AS role, 'EXECUTE ON PROCEDURE' AS perm, r.ROUTINE_NAME AS name
           FROM   information_schema.ROUTINES AS r
           WHERE  r.ROUTINE_SCHEMA = DATABASE() AND r.ROUTINE_TYPE = 'PROCEDURE'
           AND   (r.ROUTINE_NAME LIKE 'usp\_perf\_%' OR r.ROUTINE_NAME IN ('usp_describe_procedure', 'usp_mon_collect_health', 'usp_maint_database_list', 'usp_maint_backup', 'usp_maint_record', 'usp_maint_restore', 'usp_maint_restore_test',
                  'usp_maint_index', 'usp_maint_integrity_check', 'usp_maint_log_file', 'usp_maint_query_store', 'usp_maint_statistics'))
           UNION ALL
           SELECT 'dba_reader', 'SELECT ON', t.TABLE_NAME FROM information_schema.TABLES AS t WHERE t.TABLE_SCHEMA = DATABASE() AND t.TABLE_NAME IN ('log_health_check', 'log_maintenance', 'log_error')) AS x
    WHERE  EXISTS (SELECT 1 FROM mysql.user AS u WHERE u.User = x.role AND u.Host = '%')
    ORDER  BY x.role, x.name;
  DECLARE CONTINUE HANDLER FOR NOT FOUND SET v_done = TRUE;

  OPEN c;
  grant_loop: LOOP
    FETCH c INTO v_sql;
    IF v_done THEN
      LEAVE grant_loop;
    END IF;
    SET @neo_sec_sql = v_sql;
    PREPARE neo_sec_stmt FROM @neo_sec_sql;
    EXECUTE neo_sec_stmt;
    DEALLOCATE PREPARE neo_sec_stmt;
  END LOOP;
  CLOSE c;
  SET @neo_sec_sql = NULL;
END//

CREATE PROCEDURE usp_sec_grant_access(
  IN p_login_name  VARCHAR(288),  -- 권한을 받을 계정: 이름 또는 이름@호스트 (호스트를 빼면 %)
  IN p_role        VARCHAR(20),   -- READER / OPERATOR (NULL = READER)
  IN p_execute     BOOLEAN
)
BEGIN
  DECLARE v_role     VARCHAR(20) DEFAULT UPPER(COALESCE(p_role, 'READER'));
  DECLARE v_login    VARCHAR(288) DEFAULT TRIM(COALESCE(p_login_name, ''));
  DECLARE v_host     VARCHAR(255) DEFAULT IF(LOCATE('@', v_login) > 0, SUBSTRING_INDEX(v_login, '@', -1), '%');
  DECLARE v_user     VARCHAR(288) DEFAULT IF(LOCATE('@', v_login) > 0, LEFT(v_login, CHAR_LENGTH(v_login) - CHAR_LENGTH(v_host) - 1), v_login);
  DECLARE v_account  VARCHAR(600) DEFAULT CONCAT(QUOTE(v_user), '@', QUOTE(v_host));
  DECLARE v_grant    VARCHAR(20) DEFAULT IF(v_role = 'OPERATOR', 'dba_operator', 'dba_reader');
  DECLARE v_default  TEXT;

  IF v_role NOT IN ('READER', 'OPERATOR') THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '인자가 잘못되었습니다. p_role = READER / OPERATOR', MYSQL_ERRNO = 50002;
  END IF;
  IF v_user IN ('dba_reader', 'dba_operator') OR NOT EXISTS (SELECT 1 FROM mysql.user AS u WHERE u.User = v_user AND u.Host = v_host) THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '계정이 없습니다 (이름@호스트). 먼저 CREATE USER 로 만드세요.', MYSQL_ERRNO = 50002;
  END IF;

  -- 준 역할은 기본 역할이어야 접속할 때 켜진다. 이미 있던 기본 역할은 그대로 둔다
  SELECT GROUP_CONCAT(CONCAT(QUOTE(x.name), '@', QUOTE(x.host)) ORDER BY x.name SEPARATOR ', ') INTO v_default
  FROM  (SELECT CONVERT(d.DEFAULT_ROLE_USER USING utf8mb4) COLLATE utf8mb4_bin AS name, CONVERT(d.DEFAULT_ROLE_HOST USING utf8mb4) COLLATE utf8mb4_bin AS host FROM mysql.default_roles AS d WHERE d.USER = v_user AND d.HOST = v_host
         UNION SELECT v_grant COLLATE utf8mb4_bin, '%' COLLATE utf8mb4_bin) AS x;

  CALL usp_maint_queue_create();
  INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command)
  SELECT DATABASE(), x.obj, x.act, x.det, x.cmd
  FROM  (SELECT 1 AS ord, r.role AS obj, 'CREATE_ROLE' AS act, IF(u.User IS NULL, NULL, '이미 있음') AS det, IF(u.User IS NULL, CONCAT('CREATE USER ''', r.role, '''@''%'' PASSWORD EXPIRE ACCOUNT LOCK'), NULL) AS cmd
         FROM  (SELECT 'dba_reader' AS role UNION ALL SELECT 'dba_operator') AS r LEFT JOIN mysql.user AS u ON u.User = r.role AND u.Host = '%'
         WHERE  v_role = 'OPERATOR' OR r.role = 'dba_reader'
         UNION ALL SELECT 2, 'dba_operator', 'GRANT', 'dba_reader 포함', 'GRANT ''dba_reader''@''%'' TO ''dba_operator''@''%''' FROM DUAL WHERE v_role = 'OPERATOR'
         UNION ALL SELECT 3, v_grant, 'GRANT', IF(v_role = 'OPERATOR', '진단과 기록 조회 + 상태 점검, 유지보수 프로시저 (설정 변경 · 기록 삭제 제외)', '진단 프로시저 실행, 점검 · 유지보수 · 오류 기록 조회'), 'CALL usp_sec_refresh_roles()'
         UNION ALL SELECT 4, v_account, 'GRANT', IF(v_role = 'OPERATOR', 'dba_operator (dba_reader 포함)', 'dba_reader'), CONCAT('GRANT ''', v_grant, '''@''%'' TO ', v_account)
         UNION ALL SELECT 5, v_account, 'DEFAULT_ROLE', '접속하면 역할이 켜지게', CONCAT('ALTER USER ', v_account, ' DEFAULT ROLE ', v_default)) AS x
  ORDER  BY x.ord, x.obj DESC;
  CALL usp_maint_run_queue('usp_sec_grant_access', p_execute, NULL, NULL);
END//

DELIMITER ;
