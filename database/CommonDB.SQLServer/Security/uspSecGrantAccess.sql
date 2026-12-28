-- [Security] 로그인에 최소 권한 주기
--   @Role = 'READER'   : 진단 조회
--     서버   : 서버 역할 CommonDbReader (VIEW SERVER STATE, VIEW ANY DEFINITION, CONNECT ANY DATABASE)
--              사용자 테이블의 데이터는 볼 수 없다. 단, 실행 중인 쿼리의 문장과 그 안의 값은 보인다.
--     이 DB  : DbaReader
--     msdb   : 역할 CommonDbReader (백업 이력, Agent 작업 이력 조회)
--   @Role = 'OPERATOR' : READER + DbaOperator + msdb SQLAgentOperatorRole
--              ※ SQLAgentOperatorRole 은 이 서버의 모든 Agent 작업을 시작 / 중지하고 켜고 끌 수 있다 (내용은 자기 것만 고칠 수 있다).
--   로그인은 미리 만들어 둔다. 이미 있는 역할과 구성원은 건너뛴다. 회수는 ALTER ROLE / ALTER SERVER ROLE ... DROP MEMBER.
--   @Execute = 0 (기본) 이면 명령만 돌려준다. 실행은 sysadmin 이 한다.
CREATE PROCEDURE [dbo].[uspSecGrantAccess]
	@LoginName		SYSNAME,
	@Role			VARCHAR(10)		= 'READER',		-- READER / OPERATOR
	@Execute		BIT				= 0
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

	DECLARE @StartTime DATETIME2(3) = SYSDATETIME();
	SET @Role = UPPER(@Role);

	IF ISNULL(@Role, '') NOT IN ('READER', 'OPERATOR')
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. @Role = READER / OPERATOR', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF NOT EXISTS (SELECT 1 FROM sys.server_principals WHERE name COLLATE DATABASE_DEFAULT = @LoginName AND type IN ('S', 'U', 'G', 'E', 'X'))
	BEGIN
		RAISERROR(N'로그인이 없습니다: %s. 먼저 CREATE LOGIN 으로 만드세요.', 16, 1, @LoginName);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		CREATE TABLE #MaintQueue
		(
			Seq				INT				IDENTITY(1,1) PRIMARY KEY,
			DatabaseName	SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			ObjectName		NVARCHAR(512)	COLLATE DATABASE_DEFAULT NULL,
			Action			VARCHAR(40)		COLLATE DATABASE_DEFAULT NOT NULL,
			Detail			NVARCHAR(4000)	COLLATE DATABASE_DEFAULT NULL,
			Command			NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL,
			DependsOn		INT				NULL,
			Status			VARCHAR(20)		COLLATE DATABASE_DEFAULT NULL,
			StartTime		DATETIME2(3)	NULL,
			EndTime			DATETIME2(3)	NULL,
			ErrorNumber		INT				NULL,
			ErrorMessage	NVARCHAR(4000)	COLLATE DATABASE_DEFAULT NULL
		);

		DECLARE	@L		NVARCHAR(300) = QUOTENAME(@LoginName),
				@User	NVARCHAR(MAX);

		-- 같은 로그인(SID)의 사용자가 이미 다른 이름으로 있을 수 있으므로 이름은 실행할 때 찾는다
		SET @User = N'DECLARE @u SYSNAME = (SELECT name FROM sys.database_principals WHERE sid = SUSER_SID(N''' + REPLACE(@LoginName, N'''', N'''''') + N''')), @sql NVARCHAR(MAX);'
				  + N' IF @u IS NULL BEGIN CREATE USER ' + @L + N' FOR LOGIN ' + @L + N'; SET @u = N''' + REPLACE(@LoginName, N'''', N'''''') + N'''; END;'
				  + N' IF @u <> N''dbo'' BEGIN SET @sql = N''ALTER ROLE [{role}] ADD MEMBER '' + QUOTENAME(@u); EXEC (@sql); END;';

		INSERT	#MaintQueue (DatabaseName, ObjectName, Action, Detail, Command)
		SELECT	x.db, x.obj, x.act, x.det, x.cmd
		FROM	(VALUES
				(1, N'master', N'CommonDbReader', 'SERVER_ROLE', N'VIEW SERVER STATE, VIEW ANY DEFINITION, CONNECT ANY DATABASE',
					N'IF SUSER_ID(N''CommonDbReader'') IS NULL CREATE SERVER ROLE [CommonDbReader];'
					+ N' GRANT VIEW SERVER STATE TO [CommonDbReader]; GRANT VIEW ANY DEFINITION TO [CommonDbReader]; GRANT CONNECT ANY DATABASE TO [CommonDbReader];'),
				(2, N'master', @LoginName, 'SERVER_MEMBER', N'CommonDbReader', N'ALTER SERVER ROLE [CommonDbReader] ADD MEMBER ' + @L + N';'),
				(3, DB_NAME(), @LoginName, 'DB_MEMBER', IIF(@Role = 'OPERATOR', N'DbaOperator (DbaReader 포함)', N'DbaReader'),
					REPLACE(@User, N'{role}', IIF(@Role = 'OPERATOR', N'DbaOperator', N'DbaReader'))),
				(4, N'msdb', N'CommonDbReader', 'MSDB_ROLE', N'백업 이력, Agent 작업 이력 조회',
					N'IF DATABASE_PRINCIPAL_ID(N''CommonDbReader'') IS NULL CREATE ROLE [CommonDbReader];'
					+ N' GRANT SELECT ON dbo.backupset TO [CommonDbReader];'
					+ N' GRANT SELECT ON dbo.backupmediafamily TO [CommonDbReader];'
					+ N' GRANT SELECT ON dbo.backupfile TO [CommonDbReader];'
					+ N' GRANT SELECT ON dbo.suspect_pages TO [CommonDbReader];'
					+ N' GRANT SELECT ON dbo.sysjobs TO [CommonDbReader];'
					+ N' GRANT SELECT ON dbo.sysjobservers TO [CommonDbReader];'
					+ N' GRANT SELECT ON dbo.sysjobhistory TO [CommonDbReader];'
					+ N' GRANT SELECT ON dbo.sysjobactivity TO [CommonDbReader];'
					+ N' GRANT SELECT ON dbo.syscategories TO [CommonDbReader];'
					+ N' GRANT EXECUTE ON dbo.agent_datetime TO [CommonDbReader];'),
				(5, N'msdb', @LoginName, 'MSDB_MEMBER', N'CommonDbReader', REPLACE(@User, N'{role}', N'CommonDbReader')),
				(6, N'msdb', @LoginName, 'MSDB_MEMBER', N'SQLAgentOperatorRole', IIF(@Role = 'OPERATOR', REPLACE(@User, N'{role}', N'SQLAgentOperatorRole'), NULL))
				) AS x(seq, db, obj, act, det, cmd)
		WHERE	x.cmd IS NOT NULL
		ORDER BY x.seq;

		DECLARE @FailedCount INT, @Proc SYSNAME = OBJECT_NAME(@@PROCID);
		EXEC dbo.uspMaintRunQueue @Proc, @Execute, NULL, @StartTime, @FailedCount OUTPUT;

		IF @FailedCount > 0
			RAISERROR(N'%d 건이 실패했습니다. 결과셋 또는 dbo.LogMaintenance 를 확인하세요.', 16, 1, @FailedCount);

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
EXEC dbo.uspSecGrantAccess N'DOMAIN\dba.reader'
EXEC dbo.uspSecGrantAccess N'DOMAIN\dba.operator', 'OPERATOR', @Execute = 1
*/
