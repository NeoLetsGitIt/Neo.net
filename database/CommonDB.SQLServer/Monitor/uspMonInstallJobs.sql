-- [Monitor] SQL Server Agent 작업 등록
--   점검 · 수집 · 알림과 유지보수 작업을 Agent 작업으로 만든다. 작업 이름은 '{이 DB} - ...' 이다.
--     상태 점검    30분마다              uspMonCollectHealth → uspMonNotify 'ALERT'
--     성능 수집    15분마다              uspMonCollectPerf
--     일일 보고    매일 @ReportTime      uspMonNotify 'DAILY'
--     이력 정리    일요일 05:00          uspMaintCleanupHistory
--     전체 백업    매일 01:00            uspMaintBackup FULL (전체 DB)            ┐ 꺼진 상태로 등록한다.
--     로그 백업    30분마다              uspMaintBackup LOG  (사용자 DB)          │ @EnableBackup = 1 이면 켠다
--     무결성 검사  일요일 03:00          uspMaintIntegrityCheck (전체 DB)         ┐ 꺼진 상태로 등록한다.
--     인덱스 정리  토요일 03:00          uspMaintIndex → uspMaintStatistics       ┘ @EnableMaintenance = 1 이면 켠다
--     복원 테스트  일요일 06:00          uspMaintRestoreTest (사용자 DB)           꺼진 상태로 등록. @EnableRestoreTest = 1 이면 켠다
--   ※ 다른 백업 도구를 쓰고 있으면 백업 작업을 켜지 말 것. 로그 백업을 두 곳에서 받으면 복원에 필요한 로그가 나뉜다.
--   ※ uspMaintBackup 은 오래된 백업 파일을 지우지 않는다. 켜기 전에 보존 방법을 먼저 정할 것.
--   같은 이름의 작업이 있으면 건너뛴다. @Replace = 1 이면 지우고 다시 만든다 (작업 이력도 지워진다).
--   @Execute = 0 (기본) 이면 만들지 않고 명령만 돌려준다. Express 에디션에는 Agent 가 없다.
CREATE PROCEDURE [dbo].[uspMonInstallJobs]
	@Recipients			NVARCHAR(1000),					-- 알림 메일을 받을 사람 (여러 명은 ; 로 구분)
	@ProfileName		SYSNAME			= NULL,			-- Database Mail 프로필. NULL = 기본 프로필
	@ReportTime			TIME(0)			= '08:00',		-- 일일 보고 시각
	@BackupDirectory	NVARCHAR(1024)	= NULL,			-- NULL = 인스턴스 기본 백업 경로
	@EnableBackup		BIT				= 0,
	@EnableMaintenance	BIT				= 0,
	@Replace			BIT				= 0,
	@Execute			BIT				= 0,
	@EnableRestoreTest	BIT				= 0				-- 원본 크기만큼 디스크와 I/O 를 쓴다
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

	IF ISNULL(LTRIM(@Recipients), N'') = N'' OR @ReportTime IS NULL
	BEGIN
		RAISERROR(N'@Recipients 와 @ReportTime 이 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF CAST(SERVERPROPERTY('EngineEdition') AS INT) = 4
	BEGIN
		RAISERROR(N'Express 에디션에는 SQL Server Agent 가 없습니다. Windows 작업 스케줄러 등으로 프로시저를 직접 예약하세요.', 16, 1);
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

		DECLARE	@Db			SYSNAME = DB_NAME(),
				@Lf			NCHAR(1) = NCHAR(10),
				@StartTime	DATETIME2(3) = SYSDATETIME(),
				@MailArgs	NVARCHAR(MAX) = N', @Recipients = N''' + REPLACE(@Recipients, N'''', N'''''') + N''''
								+ ISNULL(N', @ProfileName = N''' + REPLACE(@ProfileName, N'''', N'''''') + N'''', N'') + N', @Execute = 1;',
				@DirArg		NVARCHAR(MAX) = ISNULL(N', @Directory = N''' + REPLACE(@BackupDirectory, N'''', N'''''') + N'''', N''),
				@ReportInt	INT = DATEPART(HOUR, @ReportTime) * 10000 + DATEPART(MINUTE, @ReportTime) * 100;

		-- freq_type 4 = 매일, 8 = 매주 (freq_interval 1 = 일요일, 64 = 토요일). repeat_min 이 있으면 하루 종일 그 간격으로
		DECLARE @Job TABLE (seq INT PRIMARY KEY, name NVARCHAR(100), enabled BIT, freq_type INT, freq_interval INT, repeat_min INT, start_time INT, schedule_text NVARCHAR(50), step1 NVARCHAR(MAX), step2 NVARCHAR(MAX));
		INSERT	@Job
		VALUES	(1, N'상태 점검',   1,                  4, 1,  30,   0,          N'30분마다',			N'EXEC dbo.uspMonCollectHealth;', N'EXEC dbo.uspMonNotify @Mode = ''ALERT''' + @MailArgs),
				(2, N'성능 수집',   1,                  4, 1,  15,   500,        N'15분마다',			N'EXEC dbo.uspMonCollectPerf;', NULL),
				(3, N'일일 보고',   1,                  4, 1,  NULL, @ReportInt, N'매일 ' + CONVERT(NVARCHAR(5), @ReportTime, 108), N'EXEC dbo.uspMonNotify @Mode = ''DAILY''' + @MailArgs, NULL),
				(4, N'이력 정리',   1,                  8, 1,  NULL, 50000,      N'일요일 05:00',		N'EXEC dbo.uspMaintCleanupHistory @Execute = 1;', NULL),
				(5, N'전체 백업',   @EnableBackup,      4, 1,  NULL, 10000,      N'매일 01:00',			N'EXEC dbo.uspMaintBackup N''ALL_DATABASES, -%[_]restore[_]test'', ''FULL''' + @DirArg + N', @Verify = 1, @Execute = 1;', NULL),
				(6, N'로그 백업',   @EnableBackup,      4, 1,  30,   1000,       N'30분마다',			N'EXEC dbo.uspMaintBackup N''USER_DATABASES, -%[_]restore[_]test'', ''LOG''' + @DirArg + N', @ChangeBackupType = 1, @Execute = 1;', NULL),
				(7, N'무결성 검사', @EnableMaintenance, 8, 1,  NULL, 30000,      N'일요일 03:00',		N'EXEC dbo.uspMaintIntegrityCheck N''ALL_DATABASES'', @Execute = 1;', NULL),
				(8, N'인덱스 정리', @EnableMaintenance, 8, 64, NULL, 30000,      N'토요일 03:00',		N'EXEC dbo.uspMaintIndex N''USER_DATABASES'', @Execute = 1, @TimeLimitMinutes = 180;', N'EXEC dbo.uspMaintStatistics N''USER_DATABASES'', @Execute = 1;'),
				(9, N'복원 테스트', @EnableRestoreTest, 8, 1,  NULL, 60000,      N'일요일 06:00',		N'EXEC dbo.uspMaintRestoreTest @Execute = 1;', NULL);

		INSERT	#MaintQueue (DatabaseName, ObjectName, Action, Detail, Command)
		SELECT	N'msdb', n.job_name,
				CASE WHEN e.found = 1 AND @Replace = 1 THEN 'REPLACE_JOB' ELSE 'ADD_JOB' END,
				j.schedule_text + IIF(j.enabled = 1, N' / 켜짐', N' / 꺼짐') + IIF(e.found = 1 AND @Replace = 0, N' / 같은 이름의 작업이 있어 건너뜀 (@Replace = 1 이면 다시 만듦)', N''),
				IIF(e.found = 1 AND @Replace = 0, NULL,
					N'SET XACT_ABORT ON; BEGIN TRAN;' + @Lf
					+ IIF(e.found = 1, N'EXEC msdb.dbo.sp_delete_job @job_name = ' + q.job + N';' + @Lf, N'')
					+ N'DECLARE @owner SYSNAME = SUSER_SNAME(0x01);' + @Lf
					+ N'EXEC msdb.dbo.sp_add_job @job_name = ' + q.job + N', @enabled = ' + CONVERT(NCHAR(1), j.enabled)
						+ N', @owner_login_name = @owner, @description = N''CommonDB dbo.uspMonInstallJobs 가 만든 작업'';' + @Lf
					-- 첫 단계가 실패해도 둘째 단계는 실행하고, 작업은 실패로 끝낸다 (아래 on_fail_action 4 = 지정한 단계로)
					+ N'EXEC msdb.dbo.sp_add_jobstep @job_name = ' + q.job + N', @step_id = 1, @step_name = N''1'', @subsystem = N''TSQL'', @database_name = ' + q.db
						+ N', @command = N''' + REPLACE(j.step1, N'''', N'''''') + N''''
						+ IIF(j.step2 IS NULL, N'', N', @on_success_action = 3, @on_fail_action = 4, @on_fail_step_id = 3') + N';' + @Lf
					+ ISNULL(N'EXEC msdb.dbo.sp_add_jobstep @job_name = ' + q.job + N', @step_id = 2, @step_name = N''2'', @subsystem = N''TSQL'', @database_name = ' + q.db
						+ N', @command = N''' + REPLACE(j.step2, N'''', N'''''') + N''';' + @Lf
						+ N'EXEC msdb.dbo.sp_add_jobstep @job_name = ' + q.job + N', @step_id = 3, @step_name = N''1단계 실패 뒤'', @subsystem = N''TSQL'', @database_name = ' + q.db
						+ N', @command = N''' + REPLACE(j.step2, N'''', N'''''') + N' THROW 50000, N''''1단계가 실패했습니다. 이 작업의 이력을 확인하세요.'''', 1;'';' + @Lf, N'')
					+ N'EXEC msdb.dbo.sp_add_jobschedule @job_name = ' + q.job + N', @name = ' + q.job
						+ N', @freq_type = ' + CONVERT(NVARCHAR(10), j.freq_type) + N', @freq_interval = ' + CONVERT(NVARCHAR(10), j.freq_interval)
						+ IIF(j.freq_type = 8, N', @freq_recurrence_factor = 1', N'')
						+ ISNULL(N', @freq_subday_type = 4, @freq_subday_interval = ' + CONVERT(NVARCHAR(10), j.repeat_min), N', @freq_subday_type = 1')
						+ N', @active_start_time = ' + CONVERT(NVARCHAR(10), j.start_time) + N';' + @Lf
					+ N'EXEC msdb.dbo.sp_add_jobserver @job_name = ' + q.job + N', @server_name = N''(local)'';' + @Lf
					+ N'COMMIT;')
		FROM	@Job AS j
		CROSS APPLY (SELECT job_name = @Db + N' - ' + j.name) AS n
		CROSS APPLY (SELECT job = N'N''' + REPLACE(n.job_name, N'''', N'''''') + N'''', db = N'N''' + REPLACE(@Db, N'''', N'''''') + N'''') AS q
		CROSS APPLY (SELECT found = IIF(EXISTS (SELECT 1 FROM msdb.dbo.sysjobs AS s WHERE s.name COLLATE DATABASE_DEFAULT = n.job_name COLLATE DATABASE_DEFAULT), 1, 0)) AS e
		ORDER BY j.seq;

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
EXEC dbo.uspMonInstallJobs N'dba@example.com'									-- 계획만
EXEC dbo.uspMonInstallJobs N'dba@example.com', @EnableMaintenance = 1, @Execute = 1
*/
