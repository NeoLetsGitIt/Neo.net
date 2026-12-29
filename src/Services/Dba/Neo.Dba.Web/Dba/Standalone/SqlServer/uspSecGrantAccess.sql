-- 진단에 필요한 서버 권한만 역할로 준다. 사용자 테이블의 데이터는 볼 수 없다. sysadmin 이 실행한다.
-- 회수: ALTER SERVER ROLE [DbaReaderServer] DROP MEMBER [로그인];
DECLARE @LoginName	SYSNAME		= {{@LoginName}};	-- 필수: 이미 있는 로그인
DECLARE @Role		VARCHAR(10)	= {{@Role}};		-- READER = 조회만, OPERATOR = 백업 · Agent 작업 실행까지
DECLARE @Execute	BIT			= 0;				-- 0 = 명령만 보기, 1 = 실행

IF SUSER_ID(@LoginName) IS NULL
	PRINT N'로그인이 없습니다. @LoginName 을 채우고, 없으면 CREATE LOGIN 으로 먼저 만드세요.';

DECLARE @L NVARCHAR(300) = QUOTENAME(@LoginName), @Q NVARCHAR(300) = N'N''' + REPLACE(@LoginName, N'''', N'''''') + N'''';
DECLARE @Server NVARCHAR(MAX) = N'USE [master];
IF SUSER_ID(N''DbaReaderServer'') IS NULL CREATE SERVER ROLE [DbaReaderServer];
GRANT VIEW SERVER STATE TO [DbaReaderServer];
GRANT VIEW ANY DEFINITION TO [DbaReaderServer];
GRANT CONNECT ANY DATABASE TO [DbaReaderServer];
ALTER SERVER ROLE [DbaReaderServer] ADD MEMBER ' + @L + N';';
DECLARE @Msdb NVARCHAR(MAX) = N'USE [msdb];
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE sid = SUSER_SID(' + @Q + N')) CREATE USER ' + @L + N' FOR LOGIN ' + @L + N';
GRANT SELECT ON dbo.backupset TO ' + @L + N';
GRANT SELECT ON dbo.backupmediafamily TO ' + @L + N';
GRANT SELECT ON dbo.suspect_pages TO ' + @L + N';
ALTER ROLE ' + IIF(@Role = 'OPERATOR', N'[SQLAgentOperatorRole]', N'[SQLAgentReaderRole]') + N' ADD MEMBER ' + @L + N';';
-- 백업은 DB 마다 db_backupoperator 가 필요하다 (여기서는 지금 DB)
DECLARE @Backup NVARCHAR(MAX) = N'USE ' + QUOTENAME(DB_NAME()) + N';
IF NOT EXISTS (SELECT 1 FROM sys.database_principals WHERE sid = SUSER_SID(' + @Q + N')) CREATE USER ' + @L + N' FOR LOGIN ' + @L + N';
ALTER ROLE [db_backupoperator] ADD MEMBER ' + @L + N';';

SELECT x.step, x.command
FROM (VALUES (1, @Server), (2, @Msdb), (3, IIF(@Role = 'OPERATOR', @Backup, NULL))) AS x(step, command)
WHERE x.command IS NOT NULL;

IF @Execute = 1
BEGIN
	EXEC (@Server);
	EXEC (@Msdb);
	IF @Role = 'OPERATOR' EXEC (@Backup);
END
