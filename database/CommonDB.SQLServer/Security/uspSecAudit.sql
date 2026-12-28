-- [Security] 권한 점검
--   서버와 DB 의 권한을 훑어 확인할 것을 1행씩 돌려준다. 읽기만 하고 아무것도 바꾸지 않는다.
--     서버 : SERVER_ROLE   sysadmin 등 강한 서버 역할의 구성원        SERVER_PERM  CONTROL SERVER 등 강한 권한을 직접 받은 로그인
--            SA_ENABLED    sa 로그인이 켜져 있음                      LOGIN_PWD    빈 암호 / 이름과 같은 암호 / 암호 정책 꺼짐
--     DB   : DB_ROLE       db_owner 등 강한 DB 역할의 구성원          DB_PERM      CONTROL 등 강한 권한을 직접 받은 사용자
--            PUBLIC_PERM   public / guest 에 준 권한                  ORPHAN_USER  로그인과 연결이 끊긴 사용자
--            DB_OWNER      DB 소유자 로그인이 없음                    TRUSTWORTHY  켜져 있음 (db_owner 가 sysadmin 이 될 수 있음)
--   severity: 0 참고, 1 확인 필요, 2 위험        suggestion: 고칠 때 쓸 명령 (검토한 뒤 직접 실행)
--   Windows 그룹은 그룹까지만 보인다. 구성원은 EXEC xp_logininfo N'도메인\그룹', 'members' 로 확인한다.
--   sysadmin 이 실행해야 한다. 권한이 모자라면 일부가 빠진 채 나올 수 있으므로 거절한다.
CREATE PROCEDURE [dbo].[uspSecAudit]
	@Databases		NVARCHAR(MAX)	= N'USER_DATABASES',	-- DB 점검 대상 (uspMaintDatabaseList 와 같은 형식)
	@MinSeverity	TINYINT			= 0						-- 1 = 참고 항목 제외
AS
BEGIN
	SET NOCOUNT, XACT_ABORT ON;

	--################################################
	DECLARE @INIT_TRANCOUNT			INT = @@TRANCOUNT,
	-- Declare Common Error Variable
			@ERROR_SQL_SUCCESS		INT = 0,
			@ERROR_SQL_EXCEPTION	INT = 1,
			@ERROR_INVALID_PARAM	INT = 2;
	--################################################

	IF ISNULL(IS_SRVROLEMEMBER('sysadmin'), 0) <> 1
	BEGIN
		RAISERROR(N'sysadmin 만 실행할 수 있습니다. 다른 권한으로는 보이지 않는 항목이 있어 결과를 믿을 수 없습니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		CREATE TABLE #finding
		(
			severity		TINYINT			NOT NULL,
			check_code		VARCHAR(20)		COLLATE DATABASE_DEFAULT NOT NULL,
			database_name	SYSNAME			COLLATE DATABASE_DEFAULT NULL,
			principal_name	NVARCHAR(256)	COLLATE DATABASE_DEFAULT NOT NULL,
			verdict			NVARCHAR(1000)	COLLATE DATABASE_DEFAULT NOT NULL,
			suggestion		NVARCHAR(1000)	COLLATE DATABASE_DEFAULT NULL
		);

		-- 서버 역할. 설치할 때 만들어지는 서비스 계정은 참고로만
		INSERT	#finding
		SELECT	CASE WHEN m.sid = 0x01 OR m.name LIKE N'NT SERVICE\%' OR m.name LIKE N'NT AUTHORITY\%' OR m.name LIKE N'##%' OR m.is_disabled = 1 THEN 0 ELSE 1 END,
				'SERVER_ROLE', NULL, m.name,
				r.name + N' 구성원' + CASE m.type WHEN 'G' THEN N' (Windows 그룹 - 구성원 전체가 권한을 가짐)' WHEN 'R' THEN N' (서버 역할)' ELSE N'' END + IIF(m.is_disabled = 1, N', 사용 안 함', N''),
				IIF(m.sid = 0x01, NULL, N'ALTER SERVER ROLE ' + QUOTENAME(r.name) + N' DROP MEMBER ' + QUOTENAME(m.name) + N';')
		FROM	sys.server_role_members AS rm
		JOIN	sys.server_principals AS r ON r.principal_id = rm.role_principal_id
		JOIN	sys.server_principals AS m ON m.principal_id = rm.member_principal_id
		WHERE	r.name IN (N'sysadmin', N'securityadmin', N'serveradmin', N'setupadmin', N'processadmin', N'diskadmin', N'dbcreator', N'bulkadmin')
		OR		r.name IN (N'##MS_LoginManager##', N'##MS_DatabaseManager##', N'##MS_ServerStateManager##');

		INSERT	#finding
		SELECT	IIF(p.permission_name IN (N'CONTROL SERVER', N'IMPERSONATE ANY LOGIN', N'UNSAFE ASSEMBLY') OR p.class = 101, 2, 1),
				'SERVER_PERM', NULL, g.name,
				p.permission_name + ISNULL(N' ON LOGIN ' + t.name, N'') + N' 을 직접 받음' + IIF(p.state = 'W', N' (다른 사람에게도 줄 수 있음)', N''),
				N'REVOKE ' + p.permission_name + ISNULL(N' ON LOGIN::' + QUOTENAME(t.name), N'') + N' FROM ' + QUOTENAME(g.name) + IIF(p.state = 'W', N' CASCADE', N'') + N';'
		FROM	sys.server_permissions AS p
		JOIN	sys.server_principals AS g ON g.principal_id = p.grantee_principal_id
		LEFT JOIN sys.server_principals AS t ON p.class = 101 AND t.principal_id = p.major_id
		WHERE	p.state IN ('G', 'W')
		AND		g.name NOT LIKE N'##%'
		AND		g.name NOT LIKE N'NT SERVICE\%'
		AND		g.name NOT LIKE N'NT AUTHORITY\%'
		AND		(	(p.class = 100 AND p.permission_name IN (N'CONTROL SERVER', N'IMPERSONATE ANY LOGIN', N'UNSAFE ASSEMBLY', N'EXTERNAL ACCESS ASSEMBLY', N'ALTER ANY LOGIN',
															N'ALTER ANY SERVER ROLE', N'ALTER ANY DATABASE', N'ALTER ANY CREDENTIAL', N'ALTER ANY LINKED SERVER', N'SELECT ALL USER SECURABLES'))
				OR	(p.class = 101 AND p.permission_name IN (N'IMPERSONATE', N'CONTROL', N'ALTER')));

		INSERT	#finding
		SELECT	1, 'SA_ENABLED', NULL, sl.name, N'sa 로그인이 켜져 있음 (이름이 알려진 sysadmin 이라 공격 대상이 됨)', N'ALTER LOGIN ' + QUOTENAME(sl.name) + N' DISABLE;  -- 다른 sysadmin 로그인이 있는지 먼저 확인'
		FROM	sys.sql_logins AS sl
		WHERE	sl.sid = 0x01 AND sl.is_disabled = 0;

		INSERT	#finding
		SELECT	CASE WHEN w.weak IS NULL THEN 1 WHEN sl.is_disabled = 1 THEN 1 ELSE 2 END,
				'LOGIN_PWD', NULL, sl.name, ISNULL(w.weak, N'Windows 암호 정책(CHECK_POLICY)을 적용하지 않음') + IIF(sl.is_disabled = 1, N', 사용 안 함', N''),
				IIF(w.weak IS NULL, N'ALTER LOGIN ' + QUOTENAME(sl.name) + N' WITH CHECK_POLICY = ON;', N'ALTER LOGIN ' + QUOTENAME(sl.name) + N' WITH PASSWORD = N''...'';')
		FROM	sys.sql_logins AS sl
		CROSS APPLY (SELECT weak = CASE WHEN PWDCOMPARE(N'', sl.password_hash) = 1 THEN N'암호가 비어 있음'
										WHEN PWDCOMPARE(sl.name, sl.password_hash) = 1 OR PWDCOMPARE(LOWER(sl.name), sl.password_hash) = 1 THEN N'암호가 로그인 이름과 같음' END) AS w
		WHERE	sl.name NOT LIKE N'##%'
		AND		(w.weak IS NOT NULL OR sl.is_policy_checked = 0);

		-- DB 별
		CREATE TABLE #db (database_name SYSNAME COLLATE DATABASE_DEFAULT, database_id INT, is_system BIT, is_read_only BIT, recovery_model NVARCHAR(60) COLLATE DATABASE_DEFAULT, is_writable BIT);
		INSERT #db EXEC dbo.uspMaintDatabaseList @Databases;

		INSERT	#finding
		SELECT	2, 'TRUSTWORTHY', d.name, ISNULL(SUSER_SNAME(d.owner_sid), N'?'),
				N'TRUSTWORTHY 가 켜져 있음' + IIF(IS_SRVROLEMEMBER('sysadmin', SUSER_SNAME(d.owner_sid)) = 1, N', 소유자가 sysadmin 이라 이 DB 의 db_owner 가 sysadmin 이 될 수 있음', N''),
				N'ALTER DATABASE ' + QUOTENAME(d.name) + N' SET TRUSTWORTHY OFF;'
		FROM	sys.databases AS d
		JOIN	#db AS x ON x.database_id = d.database_id
		WHERE	d.is_trustworthy_on = 1 AND d.name <> N'msdb';

		INSERT	#finding
		SELECT	1, 'DB_OWNER', d.name, N'(없음)', N'DB 소유자의 로그인이 없음', N'ALTER AUTHORIZATION ON DATABASE::' + QUOTENAME(d.name) + N' TO [sa];'
		FROM	sys.databases AS d
		JOIN	#db AS x ON x.database_id = d.database_id
		WHERE	SUSER_SNAME(d.owner_sid) IS NULL;

		DECLARE	@Db		SYSNAME,
				@Exec	NVARCHAR(300),
				@Sql	NVARCHAR(MAX) = N'
			INSERT	#finding
			SELECT	1, ''DB_ROLE'', DB_NAME(), m.name, r.name + N'' 구성원'' + IIF(m.type = ''R'', N'' (역할)'', N''''),
					N''USE '' + QUOTENAME(DB_NAME()) + N''; ALTER ROLE '' + QUOTENAME(r.name) + N'' DROP MEMBER '' + QUOTENAME(m.name) + N'';''
			FROM	sys.database_role_members AS rm
			JOIN	sys.database_principals AS r ON r.principal_id = rm.role_principal_id
			JOIN	sys.database_principals AS m ON m.principal_id = rm.member_principal_id
			WHERE	r.name IN (N''db_owner'', N''db_securityadmin'', N''db_accessadmin'', N''db_ddladmin'', N''db_backupoperator'')
			AND		m.name <> N''dbo'';

			INSERT	#finding
			SELECT	IIF(p.permission_name = N''CONTROL'', 2, 1), ''DB_PERM'', DB_NAME(), g.name,
					p.permission_name + CASE p.class WHEN 0 THEN N'' (DB 전체)'' WHEN 3 THEN N'' ON SCHEMA '' + SCHEMA_NAME(p.major_id) ELSE N'' ON USER '' + USER_NAME(p.major_id) END + N'' 을 직접 받음'',
					N''USE '' + QUOTENAME(DB_NAME()) + N''; REVOKE '' + p.permission_name + CASE p.class WHEN 0 THEN N'''' WHEN 3 THEN N'' ON SCHEMA::'' + QUOTENAME(SCHEMA_NAME(p.major_id)) ELSE N'' ON USER::'' + QUOTENAME(USER_NAME(p.major_id)) END
						+ N'' FROM '' + QUOTENAME(g.name) + IIF(p.state = ''W'', N'' CASCADE'', N'''') + N'';''
			FROM	sys.database_permissions AS p
			JOIN	sys.database_principals AS g ON g.principal_id = p.grantee_principal_id
			WHERE	p.state IN (''G'', ''W'')
			AND		g.name NOT IN (N''dbo'', N''public'', N''guest'')
			AND		g.name NOT LIKE N''##%''
			AND		p.class IN (0, 3, 4)
			AND		p.permission_name IN (N''CONTROL'', N''ALTER'', N''IMPERSONATE'', N''TAKE OWNERSHIP'', N''ALTER ANY USER'', N''ALTER ANY ROLE'', N''ALTER ANY SCHEMA'', N''UNMASK'');

			INSERT	#finding
			SELECT	1, ''PUBLIC_PERM'', DB_NAME(), g.name,
					p.permission_name + CASE p.class WHEN 0 THEN N'' (DB 전체)'' WHEN 1 THEN N'' ON '' + ISNULL(OBJECT_SCHEMA_NAME(p.major_id) + N''.'' + OBJECT_NAME(p.major_id), N''?'') ELSE N'' ON SCHEMA '' + SCHEMA_NAME(p.major_id) END
						+ IIF(g.name = N''guest'', N'' : 사용자가 없는 로그인도 쓸 수 있음'', N'' : 모든 사용자가 가짐''),
					N''USE '' + QUOTENAME(DB_NAME()) + N''; REVOKE '' + p.permission_name + CASE p.class WHEN 0 THEN N'''' WHEN 1 THEN N'' ON '' + QUOTENAME(OBJECT_SCHEMA_NAME(p.major_id)) + N''.'' + QUOTENAME(OBJECT_NAME(p.major_id)) ELSE N'' ON SCHEMA::'' + QUOTENAME(SCHEMA_NAME(p.major_id)) END
						+ N'' FROM '' + QUOTENAME(g.name) + IIF(p.state = ''W'', N'' CASCADE'', N'''') + N'';''
			FROM	sys.database_permissions AS p
			JOIN	sys.database_principals AS g ON g.principal_id = p.grantee_principal_id
			LEFT JOIN sys.all_objects AS o ON p.class = 1 AND o.object_id = p.major_id
			WHERE	p.state IN (''G'', ''W'')
			AND		g.name IN (N''public'', N''guest'')
			AND		(	(p.class = 0 AND NOT (g.name = N''public'' AND p.permission_name IN (N''CONNECT'', N''VIEW ANY COLUMN MASTER KEY DEFINITION'', N''VIEW ANY COLUMN ENCRYPTION KEY DEFINITION'')))
					OR	(p.class = 1 AND o.is_ms_shipped = 0)
					OR	p.class = 3)
			AND		DB_ID() > 4;

			INSERT	#finding
			SELECT	IIF(u.type = ''S'', 1, 0), ''ORPHAN_USER'', DB_NAME(), u.name,
					N''연결된 로그인이 없음'' + IIF(u.type = ''S'', N'''', N'' (Windows 그룹으로 들어오는 사용자일 수 있음)''),
					N''USE '' + QUOTENAME(DB_NAME()) + N''; '' + IIF(EXISTS (SELECT 1 FROM sys.server_principals AS l WHERE l.name COLLATE DATABASE_DEFAULT = u.name COLLATE DATABASE_DEFAULT AND l.type = u.type),
						N''ALTER USER '' + QUOTENAME(u.name) + N'' WITH LOGIN = '' + QUOTENAME(u.name) + N'';'', N''DROP USER '' + QUOTENAME(u.name) + N'';'')
			FROM	sys.database_principals AS u
			WHERE	u.authentication_type IN (1, 3)
			AND		u.type IN (''S'', ''U'', ''G'')
			AND		u.principal_id > 4
			AND		u.name NOT LIKE N''##%''
			AND		NOT EXISTS (SELECT 1 FROM sys.server_principals AS l WHERE l.sid = u.sid);';

		DECLARE cur CURSOR LOCAL STATIC FOR SELECT database_name FROM #db ORDER BY database_name;
		OPEN cur;
		FETCH NEXT FROM cur INTO @Db;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			SET @Exec = QUOTENAME(@Db) + N'.sys.sp_executesql';
			EXEC @Exec @Sql;
			FETCH NEXT FROM cur INTO @Db;
		END
		CLOSE cur;
		DEALLOCATE cur;

		SELECT	severity, check_code, database_name, principal_name, verdict, suggestion
		FROM	#finding
		WHERE	severity >= ISNULL(@MinSeverity, 0)
		ORDER BY severity DESC, check_code, database_name, principal_name;

		RETURN @ERROR_SQL_SUCCESS;
	END TRY
	BEGIN CATCH
		IF XACT_STATE() <> 0 AND @INIT_TRANCOUNT = 0
			ROLLBACK;

		DECLARE
			@ERROR_NUMBER		INT				= ERROR_NUMBER(),
			@ERROR_SEVERITY		INT				= ERROR_SEVERITY(),
			@ERROR_STATE		INT				= ERROR_STATE(),
			@ERROR_PROCEDURE	NVARCHAR(128)	= ERROR_PROCEDURE(),
			@ERROR_LINE			INT				= ERROR_LINE(),
			@ERROR_MESSAGE		NVARCHAR(2048)	= ERROR_MESSAGE(),
			@CALLER				NVARCHAR(MAX)	= OBJECT_NAME(@@PROCID);

		EXEC	dbo.uspLogErrorHandle
					@ERROR_NUMBER,
					@ERROR_SEVERITY,
					@ERROR_STATE,
					@ERROR_PROCEDURE,
					@ERROR_LINE,
					@ERROR_MESSAGE,
					@CALLER

		RETURN @ERROR_SQL_EXCEPTION;
	END CATCH
END
GO

/* TEST CODE
EXEC dbo.uspSecAudit
EXEC dbo.uspSecAudit N'ALL_DATABASES', @MinSeverity = 1
*/
