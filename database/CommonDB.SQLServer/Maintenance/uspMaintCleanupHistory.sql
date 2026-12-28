-- [Maintenance] 이력 정리
--   보존 기간이 지난 이력을 삭제한다. 인자가 NULL 이면 그 항목은 건드리지 않는다.
--     msdb 백업/복원 이력   : sp_delete_backuphistory              (@BackupHistoryDays)
--     msdb Agent 작업 이력  : sp_purge_jobhistory                  (@JobHistoryDays)
--     msdb Database Mail    : sysmail_delete_mailitems_sp / log_sp (@MailHistoryDays)
--     dbo.LogMaintenance / dbo.LogError / dbo.LogDatabase (이 DB)   (@MaintenanceLogDays / @ErrorLogDays / @DatabaseLogDays)
--     dbo.LogConfigRequest (이 DB)                                  (@ConfigRequestLogDays)
--     dbo.LogHealthCheck / dbo.LogPerfMetric (이 DB)                (@HealthLogDays / @PerfMetricDays)
--     dbo.TransferData (이 DB, 내보낸 이전 데이터)                  (@TransferDataDays)
--     SQL Server 에러로그 순환 : sp_cycle_errorlog                 (@CycleErrorLog = 1)
--   이 DB 의 로그 테이블은 잠금을 짧게 유지하도록 10,000 건씩 나눠서 지운다.
CREATE PROCEDURE [dbo].[uspMaintCleanupHistory]
	@BackupHistoryDays		INT		= 90,
	@JobHistoryDays			INT		= 90,
	@MailHistoryDays		INT		= 90,
	@MaintenanceLogDays		INT		= 180,
	@ErrorLogDays			INT		= NULL,
	@DatabaseLogDays		INT		= NULL,
	@ConfigRequestLogDays	INT		= NULL,
	@TransferDataDays		INT		= NULL,
	@CycleErrorLog			BIT		= 0,
	@Execute				BIT		= 0,
	@HealthLogDays			INT		= 180,
	@PerfMetricDays			INT		= 35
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

	IF @BackupHistoryDays < 1 OR @JobHistoryDays < 1 OR @MailHistoryDays < 1
	OR @MaintenanceLogDays < 1 OR @ErrorLogDays < 1 OR @DatabaseLogDays < 1 OR @ConfigRequestLogDays < 1 OR @TransferDataDays < 1
	OR @HealthLogDays < 1 OR @PerfMetricDays < 1
	BEGIN
		RAISERROR(N'보존 일수는 1 이상이어야 합니다 (NULL = 정리 안 함).', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF @Execute = 1 AND @@TRANCOUNT > 0
	BEGIN
		RAISERROR(N'트랜잭션 안에서는 실행할 수 없습니다.', 16, 1);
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

		DECLARE	@Me		SYSNAME = DB_NAME(),
				@Today	DATE = CAST(SYSDATETIME() AS DATE);

		-- 일수 → 기준일 문자열 (yyyy-MM-dd)
		DECLARE @Cut TABLE (Item VARCHAR(40), Days INT, CutDate NVARCHAR(10));
		INSERT @Cut
		SELECT Item, Days, CONVERT(NVARCHAR(10), DATEADD(DAY, -Days, @Today), 120)
		FROM (VALUES ('BACKUP_HISTORY', @BackupHistoryDays), ('JOB_HISTORY', @JobHistoryDays), ('MAIL_HISTORY', @MailHistoryDays),
					 ('LOG_MAINTENANCE', @MaintenanceLogDays), ('LOG_ERROR', @ErrorLogDays), ('LOG_DATABASE', @DatabaseLogDays),
					 ('LOG_CONFIG_REQUEST', @ConfigRequestLogDays), ('TRANSFER_DATA', @TransferDataDays),
					 ('LOG_HEALTH', @HealthLogDays), ('PERF_METRIC', @PerfMetricDays)) AS v(Item, Days)
		WHERE Days IS NOT NULL;

		INSERT #MaintQueue (DatabaseName, ObjectName, Action, Detail, Command)
		SELECT	x.Db, x.Obj, c.Item,
				N'보존 ' + CONVERT(NVARCHAR(10), c.Days) + N'일 / ' + c.CutDate + N' 이전 삭제'
					+ IIF(x.Cmd IS NULL, N' / 대상 프로시저 없음 - 건너뜀', N''),
				x.Cmd
		FROM	@Cut AS c
		CROSS APPLY (
			SELECT	Db = N'msdb', Obj = N'msdb.dbo.sp_delete_backuphistory',
					Cmd = N'EXEC msdb.dbo.sp_delete_backuphistory @oldest_date = ''' + c.CutDate + N''';'
			WHERE	c.Item = 'BACKUP_HISTORY'
			UNION ALL
			SELECT	N'msdb', N'msdb.dbo.sp_purge_jobhistory',
					IIF(OBJECT_ID(N'msdb.dbo.sp_purge_jobhistory') IS NULL, NULL,
						N'EXEC msdb.dbo.sp_purge_jobhistory @oldest_date = ''' + c.CutDate + N''';')
			WHERE	c.Item = 'JOB_HISTORY'
			UNION ALL
			SELECT	N'msdb', N'msdb.dbo.sysmail_delete_mailitems_sp / sysmail_delete_log_sp',
					IIF(OBJECT_ID(N'msdb.dbo.sysmail_delete_mailitems_sp') IS NULL, NULL,
						N'EXEC msdb.dbo.sysmail_delete_mailitems_sp @sent_before = ''' + c.CutDate + N''';'
						+ N' EXEC msdb.dbo.sysmail_delete_log_sp @logged_before = ''' + c.CutDate + N''';')
			WHERE	c.Item = 'MAIL_HISTORY'
			UNION ALL
			SELECT	@Me, N'dbo.' + t.TableName,
					N'DECLARE @n INT = 1; WHILE @n > 0 BEGIN DELETE TOP (10000) FROM dbo.' + QUOTENAME(t.TableName)
					+ N' WHERE ' + QUOTENAME(t.TimeColumn) + N' < ''' + c.CutDate + N'''; SET @n = @@ROWCOUNT; END'
			FROM	(VALUES ('LOG_MAINTENANCE', N'LogMaintenance', N'StartTime'),
							('LOG_ERROR',       N'LogError',       N'ErrorTime'),
							('LOG_DATABASE',    N'LogDatabase',    N'PostTime'),
							('LOG_CONFIG_REQUEST', N'LogConfigRequest', N'requested_at'),
							('TRANSFER_DATA',   N'TransferData',   N'registered'),
							('LOG_HEALTH',      N'LogHealthCheck', N'CheckTime'),
							('PERF_METRIC',     N'LogPerfMetric',  N'CollectTime')) AS t(Item, TableName, TimeColumn)
			WHERE	t.Item = c.Item
		) AS x
		ORDER BY CASE c.Item WHEN 'BACKUP_HISTORY' THEN 1 WHEN 'JOB_HISTORY' THEN 2 WHEN 'MAIL_HISTORY' THEN 3
							 WHEN 'LOG_MAINTENANCE' THEN 4 WHEN 'LOG_ERROR' THEN 5 WHEN 'LOG_DATABASE' THEN 6 ELSE 7 END;

		IF @CycleErrorLog = 1
			INSERT #MaintQueue (DatabaseName, ObjectName, Action, Detail, Command)
			VALUES (N'master', N'sp_cycle_errorlog', 'CYCLE_ERRORLOG', N'현재 에러로그를 닫고 새 파일 시작', N'EXEC master.sys.sp_cycle_errorlog;');

		IF NOT EXISTS (SELECT 1 FROM #MaintQueue)
			PRINT N'정리할 항목이 없습니다 (모든 인자가 NULL).';

		DECLARE @FailedCount INT, @Proc SYSNAME = OBJECT_NAME(@@PROCID);
		EXEC dbo.uspMaintRunQueue @Proc, @Execute, NULL, @StartTime, @FailedCount OUTPUT;

		IF @FailedCount > 0
			RAISERROR(N'%d 건이 실패했습니다. 결과셋 또는 dbo.LogMaintenance 를 확인하세요.', 16, 1, @FailedCount);

		RETURN @ERROR_SQL_SUCCESS;
	END TRY
	BEGIN CATCH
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
EXEC dbo.uspMaintCleanupHistory										-- 계획만
EXEC dbo.uspMaintCleanupHistory @ErrorLogDays = 365, @Execute = 1
*/
