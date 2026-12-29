DELIMITER //
-- [Security] 권한 점검   (SQL Server: dbo.uspSecAudit)
--   확인할 것을 1행씩 돌려준다. 읽기만 하고 아무것도 바꾸지 않는다.
--     ADMIN        관리자와 같은 권한을 가진 계정. 아무 데서나(호스트 %) 들어올 수 있으면 위험
--     GLOBAL_PERM  관리자가 아닌데 모든 DB 를 읽거나 쓰는 계정
--     FILE_PERM    서버의 파일을 읽고 쓰는 FILE 권한
--     LOGIN_PWD    암호가 없음 · 계정 이름과 같음 (mysql_native_password 만. ed25519 로 저장된 암호는 비교할 수 없다)
--     PUBLIC_PERM  모든 계정(PUBLIC)에게 준 DB 권한
--     ANONYMOUS    이름 없는 계정
--     SSL_OFF      밖에서 암호화하지 않고 접속할 수 있음
--     DEFINER      관리자의 권한으로 도는 프로시저 · 함수를 DB 단위로 부를 수 있는 계정 / 만든 계정이 없어져 실행되지 않는 것
--   severity: 0 참고, 1 확인 필요, 2 위험        suggestion: 고칠 때 쓸 명령 (검토한 뒤 직접 실행)
--   만든 계정(배포 계정)의 권한으로 돌므로 아무에게나 EXECUTE 를 주지 않는다. 그 계정이 mysql DB 를 읽을 수 있어야 한다.
CREATE OR REPLACE PROCEDURE usp_sec_audit(
  IN p_min_severity  INT   -- 1 = 참고 항목 제외 (NULL = 전부)
)
BEGIN
  DROP TEMPORARY TABLE IF EXISTS tmp_sec_finding;
  CREATE TEMPORARY TABLE tmp_sec_finding (severity INT NOT NULL, check_code VARCHAR(20) NOT NULL, database_name VARCHAR(64) NULL, principal_name VARCHAR(300) NOT NULL, verdict TEXT NOT NULL, suggestion TEXT NULL)
    ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci;

  -- 잠긴 계정과 역할은 로그인할 수 없으므로 뺀다. 관리자 = SUPER, 또는 계정을 만들면서 권한을 나눠 줄 수 있음, 또는 mysql DB 를 고칠 수 있음
  DROP TEMPORARY TABLE IF EXISTS tmp_sec_account;
  CREATE TEMPORARY TABLE tmp_sec_account ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_bin
  SELECT CAST(u.User AS CHAR(128)) AS user_name, CAST(u.Host AS CHAR(255)) AS host_name, CONCAT(QUOTE(u.User), '@', QUOTE(u.Host)) AS account,
         u.Host IN ('localhost', '127.0.0.1', '::1') AS is_local, u.File_priv = 'Y' AS has_file, CAST(u.plugin AS CHAR(64)) AS plugin, CAST(u.authentication_string AS CHAR(255)) AS secret, u.ssl_type = '' AS plain_ok,
         JSON_EXISTS(g.Priv, '$.auth_or') AS has_other, u.Super_priv = 'Y' OR (u.Create_user_priv = 'Y' AND u.Grant_priv = 'Y') OR (u.Update_priv = 'Y' AND u.Insert_priv = 'Y') AS is_admin,
         CONCAT_WS(', ', IF(u.Select_priv = 'Y', 'SELECT', NULL), IF(u.Insert_priv = 'Y', 'INSERT', NULL), IF(u.Update_priv = 'Y', 'UPDATE', NULL), IF(u.Delete_priv = 'Y', 'DELETE', NULL), IF(u.Drop_priv = 'Y', 'DROP', NULL), IF(u.Alter_priv = 'Y', 'ALTER', NULL), IF(u.Execute_priv = 'Y', 'EXECUTE', NULL)) AS perms
  FROM   mysql.user AS u JOIN mysql.global_priv AS g ON g.User = u.User AND g.Host = u.Host
  WHERE  u.is_role = 'N' AND u.User <> 'PUBLIC' AND COALESCE(JSON_VALUE(g.Priv, '$.account_locked'), '0') NOT IN ('1', 'true');

  INSERT INTO tmp_sec_finding
  SELECT CASE WHEN a.host_name LIKE '%\%%' THEN 2 WHEN a.user_name = 'root' AND a.is_local THEN 0 ELSE 1 END, 'ADMIN', NULL, a.account,
         CONCAT('관리자와 같은 권한', IF(a.host_name LIKE '%\%%', CONCAT('을 가지고 밖에서 들어올 수 있음 (호스트 ', a.host_name, ')'), '')),
         IF(a.host_name LIKE '%\%%', CONCAT('RENAME USER ', a.account, ' TO ', QUOTE(a.user_name), '@''<관리용 컴퓨터 주소>'';  -- 이 계정이 만든 프로시저 · 뷰 · 이벤트는 실행되지 않게 되므로 먼저 확인'), NULL)
  FROM   tmp_sec_account AS a WHERE a.is_admin;

  INSERT INTO tmp_sec_finding
  SELECT 1, 'GLOBAL_PERM', NULL, a.account, CONCAT('모든 DB 에 ', a.perms), CONCAT('REVOKE ', a.perms, ' ON *.* FROM ', a.account, ';  -- 필요한 DB 에만 다시 준다')
  FROM   tmp_sec_account AS a WHERE NOT a.is_admin AND a.perms <> '';

  INSERT INTO tmp_sec_finding
  SELECT IF(COALESCE(@@global.secure_file_priv, '') = '', 2, 1), 'FILE_PERM', NULL, a.account,
         CONCAT('서버의 파일을 읽고 쓸 수 있음 (', IF(COALESCE(@@global.secure_file_priv, '') = '', '폴더 제한 없음', CONCAT(@@global.secure_file_priv, ' 안에서만')), ')'), CONCAT('REVOKE FILE ON *.* FROM ', a.account, ';')
  FROM   tmp_sec_account AS a WHERE NOT a.is_admin AND a.has_file;

  INSERT INTO tmp_sec_finding
  SELECT 2, 'ANONYMOUS', NULL, a.account, '이름 없는 계정: 아무 이름으로나 들어올 수 있음', CONCAT('DROP USER ', a.account, ';') FROM tmp_sec_account AS a WHERE a.user_name = '';

  INSERT INTO tmp_sec_finding
  SELECT 2, 'LOGIN_PWD', NULL, a.account, IF(a.secret = '', '암호가 없음', '암호가 계정 이름과 같음'), CONCAT('ALTER USER ', a.account, ' IDENTIFIED BY ''...'';')
  FROM   tmp_sec_account AS a
  WHERE  a.plugin IN ('', 'mysql_native_password') AND ((a.secret = '' AND NOT a.has_other) OR a.secret = CONCAT('*', UPPER(SHA1(UNHEX(SHA1(a.user_name))))));

  INSERT INTO tmp_sec_finding
  SELECT 1, 'PUBLIC_PERM', d.Db, 'PUBLIC', CONCAT('모든 계정이 ', d.Db, ' 에 권한을 가짐'), 'SHOW GRANTS FOR PUBLIC 으로 확인하고 REVOKE … FROM PUBLIC;'
  FROM   mysql.db AS d WHERE d.User = 'PUBLIC';

  INSERT INTO tmp_sec_finding
  SELECT 1, 'SSL_OFF', NULL, '(서버 전체)', CONCAT('암호화하지 않은 접속을 받음 (require_secure_transport = OFF). 밖에서 들어올 수 있는 계정 ', COUNT(*), '개'), 'SET GLOBAL require_secure_transport = ON;  -- 설정 파일에도 적는다. 암호화하지 않는 프로그램이 없는지 먼저 확인'
  FROM   tmp_sec_account AS a WHERE NOT a.is_local AND a.plain_ok AND NOT @@global.require_secure_transport HAVING COUNT(*) > 0;

  -- 계정마다 권한이 하나로 모이지 않는다: 여기서는 DB 단위로 EXECUTE 를 받은 것만 본다 (모든 DB 에 받은 것은 GLOBAL_PERM)
  INSERT INTO tmp_sec_finding
  SELECT 1, 'DEFINER', r.ROUTINE_SCHEMA, CONCAT(QUOTE(d.User), '@', QUOTE(d.Host)), CONCAT('관리자 권한으로 도는 프로시저 · 함수 ', COUNT(*), '개를 모두 부를 수 있음 (', d.Db, ' 에 EXECUTE)'),
         CONCAT('REVOKE EXECUTE ON `', d.Db, '`.* FROM ', QUOTE(d.User), '@', QUOTE(d.Host), ';  -- 필요한 것만 GRANT EXECUTE ON PROCEDURE 로 다시 준다')
  FROM   mysql.db AS d JOIN information_schema.ROUTINES AS r ON r.ROUTINE_SCHEMA LIKE d.Db AND r.SECURITY_TYPE = 'DEFINER'
  JOIN   tmp_sec_account AS a ON a.is_admin AND CONCAT(a.user_name, '@', a.host_name) = r.DEFINER
  WHERE  d.Execute_priv = 'Y' AND NOT EXISTS (SELECT 1 FROM mysql.user AS u WHERE u.User = d.User AND u.Host = d.Host AND u.Super_priv = 'Y')
  GROUP  BY r.ROUTINE_SCHEMA, d.User, d.Host, d.Db;

  INSERT INTO tmp_sec_finding
  SELECT 1, 'DEFINER', r.ROUTINE_SCHEMA, r.DEFINER, CONCAT('만든 계정이 없어 실행할 수 없는 프로시저 · 함수 ', COUNT(*), '개 (예: ', MIN(r.ROUTINE_NAME), ')'), '계정을 다시 만들거나, 다른 계정으로 다시 배포한다'
  FROM   information_schema.ROUTINES AS r
  WHERE  r.SECURITY_TYPE = 'DEFINER' AND r.ROUTINE_SCHEMA NOT IN ('mysql', 'sys') AND NOT EXISTS (SELECT 1 FROM mysql.user AS u WHERE CONCAT(u.User, '@', u.Host) = r.DEFINER)
  GROUP  BY r.ROUTINE_SCHEMA, r.DEFINER;

  DROP TEMPORARY TABLE tmp_sec_account;
  SELECT f.severity, f.check_code, f.database_name, f.principal_name, f.verdict, f.suggestion FROM tmp_sec_finding AS f
  WHERE  f.severity >= COALESCE(p_min_severity, 0) ORDER BY f.severity DESC, f.check_code, f.database_name, f.principal_name, f.verdict;
  DROP TEMPORARY TABLE tmp_sec_finding;
END//
DELIMITER ;
