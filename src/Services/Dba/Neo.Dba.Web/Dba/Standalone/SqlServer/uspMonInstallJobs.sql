-- 화면의 기능은 CommonDB 의 프로시저를 부르는 작업 9개를 등록한다. CommonDB 가 없는 서버에는 부를 것이 없으므로
-- SQL Server 의 명령만으로 도는 핵심 작업 2개(매일 전체 백업, 매주 무결성 검사)를 등록하고, 실패하면 메일로 알린다.
-- 로그 백업 · 인덱스 · 통계 작업은 그 기능의 Query 를 작업 단계로 넣어 같은 방법으로 추가한다. Express 에디션에는 Agent 가 없다.
DECLARE @Recipients			NVARCHAR(1000)	= {{@Recipients}};		-- 필수: 알림 메일을 받을 사람 (Database Mail 과 Agent 의 메일 프로필이 먼저 설정되어 있어야 한다)
DECLARE @BackupDirectory	NVARCHAR(1024)	= {{@BackupDirectory}};	-- NULL = 인스턴스 기본 백업 경로
DECLARE @EnableBackup		BIT				= {{@EnableBackup}};		-- 다른 백업 도구를 쓰고 있으면 켜지 않는다
DECLARE @EnableMaintenance	BIT				= {{@EnableMaintenance}};
DECLARE @Execute			BIT				= 0;						-- 0 = 등록할 내용만 보기, 1 = 등록

SET @BackupDirectory = ISNULL(@BackupDirectory, CONVERT(NVARCHAR(1024), SERVERPROPERTY('InstanceDefaultBackupPath')));

DECLARE @Job TABLE (name SYSNAME, enabled BIT, freq_type INT, start_time INT, schedule_text NVARCHAR(50), command NVARCHAR(MAX));
INSERT @Job VALUES
(N'DBA - 전체 백업', @EnableBackup, 4, 10000, N'매일 01:00', N'DECLARE @db SYSNAME, @file NVARCHAR(2000), @failed INT = 0;
DECLARE c CURSOR LOCAL STATIC FOR SELECT name FROM sys.databases WHERE database_id <> 2 AND state = 0 AND source_database_id IS NULL;
OPEN c;
FETCH NEXT FROM c INTO @db;
WHILE @@FETCH_STATUS = 0
BEGIN
	SET @file = N''' + REPLACE(@BackupDirectory, N'''', N'''''') + N'/'' + @db + N''_FULL_'' + FORMAT(SYSDATETIME(), ''yyyyMMdd_HHmmss'') + N''.bak'';
	BEGIN TRY BACKUP DATABASE @db TO DISK = @file WITH CHECKSUM; END TRY
	BEGIN CATCH SET @failed += 1; PRINT @db + N'': '' + ERROR_MESSAGE(); END CATCH
	FETCH NEXT FROM c INTO @db;
END
IF @failed > 0 THROW 50000, N''실패한 백업이 있습니다.'', 1;'),
(N'DBA - 무결성 검사', @EnableMaintenance, 8, 30000, N'일요일 03:00', N'DECLARE @db SYSNAME, @failed INT = 0;
DECLARE c CURSOR LOCAL STATIC FOR SELECT name FROM sys.databases WHERE database_id <> 2 AND state = 0 AND source_database_id IS NULL;
OPEN c;
FETCH NEXT FROM c INTO @db;
WHILE @@FETCH_STATUS = 0
BEGIN
	BEGIN TRY DBCC CHECKDB (@db) WITH NO_INFOMSGS, ALL_ERRORMSGS; IF @@ERROR <> 0 SET @failed += 1; END TRY
	BEGIN CATCH SET @failed += 1; PRINT @db + N'': '' + ERROR_MESSAGE(); END CATCH
	FETCH NEXT FROM c INTO @db;
END
IF @failed > 0 THROW 50000, N''무결성 검사에서 오류가 나왔습니다.'', 1;');

SELECT	j.name, enabled = j.enabled, schedule = j.schedule_text, j.command,
		note = IIF(EXISTS (SELECT 1 FROM msdb.dbo.sysjobs AS s WHERE s.name COLLATE DATABASE_DEFAULT = j.name COLLATE DATABASE_DEFAULT), N'같은 이름의 작업이 있어 건너뜀', N'')
FROM	@Job AS j;

IF @Execute = 1
BEGIN
	IF ISNULL(@Recipients, N'') = N'' THROW 50000, N'@Recipients 가 필요합니다.', 1;
	SET XACT_ABORT ON;
	BEGIN TRAN;
	IF EXISTS (SELECT 1 FROM msdb.dbo.sysoperators WHERE name = N'DBA')
		EXEC msdb.dbo.sp_update_operator @name = N'DBA', @email_address = @Recipients;
	ELSE
		EXEC msdb.dbo.sp_add_operator @name = N'DBA', @email_address = @Recipients;

	DECLARE @name SYSNAME, @enabled BIT, @freq INT, @start INT, @recur INT, @command NVARCHAR(MAX), @owner SYSNAME = SUSER_SNAME(0x01);
	DECLARE job CURSOR LOCAL STATIC FOR
		SELECT j.name, j.enabled, j.freq_type, j.start_time, IIF(j.freq_type = 8, 1, 0), j.command FROM @Job AS j
		WHERE NOT EXISTS (SELECT 1 FROM msdb.dbo.sysjobs AS s WHERE s.name COLLATE DATABASE_DEFAULT = j.name COLLATE DATABASE_DEFAULT);
	OPEN job;
	FETCH NEXT FROM job INTO @name, @enabled, @freq, @start, @recur, @command;
	WHILE @@FETCH_STATUS = 0
	BEGIN
		EXEC msdb.dbo.sp_add_job @job_name = @name, @enabled = @enabled, @owner_login_name = @owner, @notify_level_email = 2, @notify_email_operator_name = N'DBA';
		EXEC msdb.dbo.sp_add_jobstep @job_name = @name, @step_name = N'1', @subsystem = N'TSQL', @database_name = N'master', @command = @command;
		EXEC msdb.dbo.sp_add_jobschedule @job_name = @name, @name = @name, @freq_type = @freq, @freq_interval = 1, @freq_recurrence_factor = @recur, @active_start_time = @start;
		EXEC msdb.dbo.sp_add_jobserver @job_name = @name, @server_name = N'(local)';
		FETCH NEXT FROM job INTO @name, @enabled, @freq, @start, @recur, @command;
	END
	COMMIT;
END
