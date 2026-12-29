-- 서버(msdb)에 쌓이는 이력만 정리한다. 화면의 기능이 함께 지우는 CommonDB 의 기록 표는 CommonDB 가 없으면 없다.
DECLARE @BackupHistoryDays	INT = {{@BackupHistoryDays}};	-- 보존 일수. NULL = 정리 안 함
DECLARE @JobHistoryDays		INT = {{@JobHistoryDays}};
DECLARE @MailHistoryDays	INT = {{@MailHistoryDays}};
DECLARE @CycleErrorLog		BIT = {{@CycleErrorLog}};	-- 1 = 에러로그를 새 파일로 바꾼다
DECLARE @Execute			BIT = 0;						-- 0 = 지울 건수만 보기, 1 = 삭제

DECLARE @Backup DATETIME = DATEADD(DAY, -@BackupHistoryDays, CAST(GETDATE() AS DATE)),
		@Job	DATETIME = DATEADD(DAY, -@JobHistoryDays, CAST(GETDATE() AS DATE)),
		@Mail	DATETIME = DATEADD(DAY, -@MailHistoryDays, CAST(GETDATE() AS DATE));

SELECT item = N'백업 이력', older_than = @Backup, rows_to_delete = COUNT(*) FROM msdb.dbo.backupset WHERE backup_finish_date < @Backup
UNION ALL
SELECT N'Agent 작업 이력', @Job, COUNT(*) FROM msdb.dbo.sysjobhistory WHERE run_date < CONVERT(INT, CONVERT(CHAR(8), @Job, 112))
UNION ALL
SELECT N'Database Mail', @Mail, COUNT(*) FROM msdb.dbo.sysmail_allitems WHERE send_request_date < @Mail;

IF @Execute = 1
BEGIN
	IF @Backup IS NOT NULL EXEC msdb.dbo.sp_delete_backuphistory @oldest_date = @Backup;
	IF @Job IS NOT NULL EXEC msdb.dbo.sp_purge_jobhistory @oldest_date = @Job;
	IF @Mail IS NOT NULL
	BEGIN
		EXEC msdb.dbo.sysmail_delete_mailitems_sp @sent_before = @Mail;
		EXEC msdb.dbo.sysmail_delete_log_sp @logged_before = @Mail;
	END
	IF @CycleErrorLog = 1 EXEC master.sys.sp_cycle_errorlog;
END
