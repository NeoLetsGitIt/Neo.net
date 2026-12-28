-- [Monitor] 서버 상태 점검 → dbo.LogHealthCheck 저장
--   uspPerfHealth 가 보여 주는 판정을 저장할 수 있는 형태로 남긴다. 자세한 원인은 uspPerfHealth 로 본다.
--     DISK / FILE_LIMIT / DB_STATE / BACKUP_FULL / BACKUP_LOG / CHECKDB / SUSPECT_PAGE / JOB / MAINT
--     (MONITOR 는 uspMonNotify 가 점검이 멈췄음을 알릴 때 남긴다)
--   Severity: 0 정상, 1 주의, 2 위험
--   항목 하나를 점검하지 못하면(권한 등) 그 항목을 "점검 실패" 주의로 남기고 나머지는 계속한다.
--   읽기만 한다 (dbo.LogHealthCheck 에 쓰는 것 제외). Agent 작업 등록은 dbo.uspMonInstallJobs.
CREATE PROCEDURE [dbo].[uspMonCollectHealth]
	@DiskWarnPct		DECIMAL(5,1)	= 20,		-- 볼륨 여유가 이 % 미만이면 주의
	@DiskCritPct		DECIMAL(5,1)	= 10,		-- 이 % 미만이면 위험
	@FullBackupHours	INT				= 168,		-- 전체 백업이 이 시간을 넘으면 위험
	@LogBackupMinutes	INT				= 120,		-- 로그 백업이 이 시간(분)을 넘으면 위험
	@CheckDbDays		INT				= 14		-- CHECKDB 성공이 이 일수를 넘으면 주의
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

	IF @DiskWarnPct IS NULL OR @DiskCritPct IS NULL OR @DiskCritPct > @DiskWarnPct
	OR ISNULL(@FullBackupHours, 0) < 1 OR ISNULL(@LogBackupMinutes, 0) < 1 OR ISNULL(@CheckDbDays, 0) < 1
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. @DiskCritPct <= @DiskWarnPct, 나머지는 1 이상이어야 합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	DECLARE @Result TABLE
	(
		CheckCode	VARCHAR(20)		COLLATE DATABASE_DEFAULT NOT NULL,
		TargetName	NVARCHAR(400)	COLLATE DATABASE_DEFAULT NOT NULL,
		Severity	TINYINT			NOT NULL,
		Verdict		NVARCHAR(400)	COLLATE DATABASE_DEFAULT NOT NULL,
		Value		DECIMAL(18,2)	NULL
	);
	DECLARE @RunId UNIQUEIDENTIFIER = NEWID(), @Now DATETIME2(3) = SYSDATETIME();

	BEGIN TRY
		-- DISK : 볼륨 여유
		BEGIN TRY
			INSERT @Result
			SELECT	'DISK', v.volume,
					CASE WHEN v.free_pct < @DiskCritPct THEN 2 WHEN v.free_pct < @DiskWarnPct THEN 1 ELSE 0 END,
					N'여유 ' + CONVERT(NVARCHAR(20), v.free_pct) + N'% (' + CONVERT(NVARCHAR(20), v.free_gb) + N' GB)',
					v.free_pct
			FROM	(
						SELECT	DISTINCT
								volume		= ISNULL(vs.volume_mount_point, N'(볼륨 이름 없음)'),
								free_gb		= CAST(vs.available_bytes / 1073741824.0 AS DECIMAL(12,1)),
								free_pct	= CAST(100.0 * vs.available_bytes / NULLIF(vs.total_bytes, 0) AS DECIMAL(5,1))
						FROM	sys.master_files AS mf
						CROSS APPLY sys.dm_os_volume_stats(mf.database_id, mf.file_id) AS vs
					) AS v;
		END TRY
		BEGIN CATCH
			INSERT @Result VALUES ('DISK', N'(점검 실패)', 1, LEFT(N'점검하지 못함: ' + ERROR_MESSAGE(), 400), NULL);
		END CATCH

		-- FILE_LIMIT : 최대 크기에 가까운 파일 (문제 있는 것만)
		BEGIN TRY
			INSERT @Result
			SELECT	'FILE_LIMIT', DB_NAME(mf.database_id) + N' / ' + mf.name, 2,
					N'최대 크기의 ' + CONVERT(NVARCHAR(20), CAST(100.0 * mf.size / mf.max_size AS DECIMAL(5,1))) + N'% 사용',
					100.0 * mf.size / mf.max_size
			FROM	sys.master_files AS mf
			WHERE	mf.max_size > 0
			AND		mf.growth > 0
			AND		100.0 * mf.size / mf.max_size > 90;
		END TRY
		BEGIN CATCH
			INSERT @Result VALUES ('FILE_LIMIT', N'(점검 실패)', 1, LEFT(N'점검하지 못함: ' + ERROR_MESSAGE(), 400), NULL);
		END CATCH

		-- DB_STATE : DB 상태와 위험한 옵션
		BEGIN TRY
			INSERT @Result
			SELECT	'DB_STATE', d.name,
					CASE WHEN d.state_desc IN (N'SUSPECT', N'RECOVERY_PENDING', N'EMERGENCY')	THEN 2
						 WHEN d.state_desc <> N'ONLINE'											THEN 1
						 WHEN d.page_verify_option_desc <> N'CHECKSUM' AND d.database_id <> 2	THEN 1
						 WHEN d.is_auto_close_on = 1 OR d.is_auto_shrink_on = 1					THEN 1
						 ELSE 0 END,
					CASE WHEN d.state_desc <> N'ONLINE'											THEN N'상태 ' + d.state_desc
						 WHEN d.page_verify_option_desc <> N'CHECKSUM' AND d.database_id <> 2	THEN N'PAGE_VERIFY 가 CHECKSUM 이 아님 (uspMaintDatabaseOption)'
						 WHEN d.is_auto_close_on = 1 OR d.is_auto_shrink_on = 1					THEN N'AUTO_CLOSE / AUTO_SHRINK 켜짐 (uspMaintDatabaseOption)'
						 ELSE N'ONLINE' END,
					NULL
			FROM	sys.databases AS d;
		END TRY
		BEGIN CATCH
			INSERT @Result VALUES ('DB_STATE', N'(점검 실패)', 1, LEFT(N'점검하지 못함: ' + ERROR_MESSAGE(), 400), NULL);
		END CATCH

		-- BACKUP_FULL / BACKUP_LOG : 마지막 백업. 가용성 그룹에서 백업 담당이 아닌 복제본은 건너뛴다
		BEGIN TRY
			;WITH b AS (
				SELECT	database_name	= bs.database_name COLLATE DATABASE_DEFAULT,
						last_full		= MAX(CASE WHEN bs.type = 'D' THEN bs.backup_finish_date END),
						last_log		= MAX(CASE WHEN bs.type = 'L' THEN bs.backup_finish_date END)
				FROM	msdb.dbo.backupset AS bs
				GROUP BY bs.database_name COLLATE DATABASE_DEFAULT
			),
			d AS (
				SELECT	d.name, d.database_id, d.recovery_model_desc, d.create_date, d.is_read_only,
						b.last_full, b.last_log,
						full_hr	= DATEDIFF(HOUR, b.last_full, GETDATE()),
						log_min	= DATEDIFF(MINUTE, b.last_log, GETDATE())
				FROM	sys.databases AS d
				LEFT JOIN b ON b.database_name = d.name COLLATE DATABASE_DEFAULT
				WHERE	d.database_id <> 2
				AND		d.state = 0
				AND		d.source_database_id IS NULL
				AND		sys.fn_hadr_backup_is_preferred_replica(d.name) = 1
			)
			INSERT @Result
			SELECT	'BACKUP_FULL', d.name,
					CASE WHEN d.last_full IS NULL AND d.create_date > DATEADD(DAY, -1, GETDATE())	THEN 1
						 WHEN d.last_full IS NULL OR d.full_hr > @FullBackupHours					THEN 2
						 ELSE 0 END,
					ISNULL(N'마지막 전체 백업 ' + CONVERT(NVARCHAR(16), d.last_full, 120), N'전체 백업 기록 없음'),
					d.full_hr
			FROM	d
			UNION ALL
			SELECT	'BACKUP_LOG', d.name,
					CASE WHEN d.last_log IS NULL AND d.create_date > DATEADD(DAY, -1, GETDATE())	THEN 1
						 WHEN d.last_log IS NULL OR d.log_min > @LogBackupMinutes					THEN 2
						 ELSE 0 END,
					ISNULL(N'마지막 로그 백업 ' + CONVERT(NVARCHAR(16), d.last_log, 120), d.recovery_model_desc + N' 복구 모델인데 로그 백업 기록 없음'),
					d.log_min
			FROM	d
			WHERE	d.database_id > 4
			AND		d.recovery_model_desc <> N'SIMPLE'
			AND		d.is_read_only = 0;
		END TRY
		BEGIN CATCH
			INSERT @Result VALUES ('BACKUP', N'(점검 실패)', 1, LEFT(N'점검하지 못함: ' + ERROR_MESSAGE(), 400), NULL);
		END CATCH

		-- CHECKDB : 마지막 무결성 검사 성공 (새 DB 는 만든 날부터 센다)
		BEGIN TRY
			INSERT @Result
			SELECT	'CHECKDB', x.name,
					IIF(ISNULL(x.days, x.age) > @CheckDbDays, 1, 0),
					ISNULL(N'마지막 성공 ' + CONVERT(NVARCHAR(10), x.last_good, 120), N'성공 기록 없음'),
					x.days
			FROM	(
						SELECT	d.name, g.last_good,
								days	= DATEDIFF(DAY, g.last_good, GETDATE()),
								age		= IIF(d.database_id <= 4, 99999, DATEDIFF(DAY, d.create_date, GETDATE()))
						FROM	sys.databases AS d
						CROSS APPLY (SELECT last_good = NULLIF(CONVERT(DATETIME, DATABASEPROPERTYEX(d.name, 'LastGoodCheckDbTime')), '19000101')) AS g
						WHERE	d.database_id <> 2
						AND		d.state = 0
						AND		d.source_database_id IS NULL
					) AS x;
		END TRY
		BEGIN CATCH
			INSERT @Result VALUES ('CHECKDB', N'(점검 실패)', 1, LEFT(N'점검하지 못함: ' + ERROR_MESSAGE(), 400), NULL);
		END CATCH

		-- SUSPECT_PAGE : 손상 페이지 (문제 있는 것만)
		BEGIN TRY
			INSERT @Result
			SELECT	'SUSPECT_PAGE', ISNULL(DB_NAME(sp.database_id), N'database_id ' + CONVERT(NVARCHAR(10), sp.database_id)), 2,
					N'손상 페이지 ' + CONVERT(NVARCHAR(10), COUNT(*)) + N'개, 마지막 ' + CONVERT(NVARCHAR(16), MAX(sp.last_update_date), 120),
					COUNT(*)
			FROM	msdb.dbo.suspect_pages AS sp
			WHERE	sp.event_type IN (1, 2, 3)
			GROUP BY sp.database_id;
		END TRY
		BEGIN CATCH
			INSERT @Result VALUES ('SUSPECT_PAGE', N'(점검 실패)', 1, LEFT(N'점검하지 못함: ' + ERROR_MESSAGE(), 400), NULL);
		END CATCH

		-- JOB : 켜져 있는 Agent 작업의 마지막 실행 결과
		BEGIN TRY
			INSERT @Result
			SELECT	'JOB', j.name,
					IIF(js.last_run_outcome = 0, 2, 0),
					LEFT(CASE js.last_run_outcome WHEN 0 THEN N'실패: ' + ISNULL(js.last_outcome_message, N'') WHEN 1 THEN N'성공' WHEN 3 THEN N'취소' ELSE N'실행 기록 없음' END, 400),
					NULL
			FROM	msdb.dbo.sysjobs AS j
			JOIN	msdb.dbo.sysjobservers AS js ON js.job_id = j.job_id
			WHERE	j.enabled = 1;
		END TRY
		BEGIN CATCH
			INSERT @Result VALUES ('JOB', N'(점검 실패)', 1, LEFT(N'점검하지 못함: ' + ERROR_MESSAGE(), 400), NULL);
		END CATCH

		-- MAINT : 최근 24시간 유지보수 명령 실패 (문제 있는 것만)
		BEGIN TRY
			INSERT @Result
			SELECT	'MAINT', lm.ProcedureName + N' / ' + lm.DatabaseName, 2,
					LEFT(N'실패 ' + CONVERT(NVARCHAR(10), COUNT(*)) + N'건: ' + ISNULL(MAX(lm.ErrorMessage), N''), 400),
					COUNT(*)
			FROM	dbo.LogMaintenance AS lm
			WHERE	lm.Status = 'FAILED'
			AND		lm.StartTime > DATEADD(HOUR, -24, SYSDATETIME())
			GROUP BY lm.ProcedureName, lm.DatabaseName;
		END TRY
		BEGIN CATCH
			INSERT @Result VALUES ('MAINT', N'(점검 실패)', 1, LEFT(N'점검하지 못함: ' + ERROR_MESSAGE(), 400), NULL);
		END CATCH

		INSERT dbo.LogHealthCheck (RunID, CheckTime, ServerName, CheckCode, TargetName, Severity, Verdict, Value)
		SELECT	@RunId, @Now, CONVERT(SYSNAME, SERVERPROPERTY('ServerName')), CheckCode, TargetName, Severity, Verdict, Value
		FROM	@Result;

		SELECT	check_code = CheckCode, target_name = TargetName, severity = Severity, verdict = Verdict, value = Value
		FROM	@Result
		ORDER BY Severity DESC, CheckCode, TargetName;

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
EXEC dbo.uspMonCollectHealth
SELECT * FROM dbo.LogHealthCheck WHERE Severity > 0 ORDER BY HealthCheckID DESC
*/
