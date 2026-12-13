-- [Maintenance] 트랜잭션 로그 파일 축소
--   일회성 작업(대량 적재, 인덱스 재구성 등)으로 커진 로그 파일을 @TargetSizeMB 로 되돌린다.
--   대상 : 로그 파일 합계가 @TargetSizeMB * (1 + @GrowthMarginPct/100) 를 넘고, 사용 중인 로그가 @TargetSizeMB 보다 작은 DB
--   제외 : 로그 재사용이 막힌 DB (ACTIVE_TRANSACTION, REPLICATION, AVAILABILITY_REPLICA 등 - 축소해도 줄지 않음)
--          NOTHING / CHECKPOINT / OLDEST_PAGE 는 축소 가능. LOG_BACKUP 대기는 활성 VLF 위치에 따라 일부만 줄 수 있어 포함하되 detail 에 표시한다.
--   로그 파일이 여러 개면 목표 크기를 파일 수로 나눠 각각 축소한다.
--   ※ 로그는 다시 자라야 할 크기라면 축소하지 말 것 (자동 증가 동안 쓰기가 멈추고 VLF 가 늘어난다).
--     정기 작업이 아니라 필요할 때 실행하는 용도다.
CREATE PROCEDURE [dbo].[uspMaintLogFile]
	@Databases			NVARCHAR(MAX)	= NULL,			-- NULL = 현재 DB, 'USER_DATABASES', 'Db1,-Db2'
	@TargetSizeMB		INT				= 1024,			-- 축소 목표 (로그 파일 합계)
	@GrowthMarginPct	INT				= 20,			-- 목표보다 이만큼 이상 클 때만 축소
	@Execute			BIT				= 0,
	@TimeLimitMinutes	INT				= NULL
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

	IF @TargetSizeMB < 1 OR @GrowthMarginPct < 0
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. @TargetSizeMB >= 1, @GrowthMarginPct >= 0', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF @Execute = 1 AND @@TRANCOUNT > 0
	BEGIN
		RAISERROR(N'트랜잭션 안에서는 실행할 수 없습니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	CREATE TABLE #db (database_name SYSNAME COLLATE DATABASE_DEFAULT, database_id INT, is_system BIT, is_read_only BIT, recovery_model NVARCHAR(60) COLLATE DATABASE_DEFAULT, is_writable BIT);
	INSERT #db EXEC dbo.uspMaintDatabaseList @Databases;
	IF NOT EXISTS (SELECT 1 FROM #db)
	BEGIN
		RAISERROR(N'대상 DB 가 없습니다: %s', 16, 1, @Databases);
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

		WITH db AS
		(
			SELECT	d.database_name, d.database_id, d.is_writable,
					reuse_wait	= sd.log_reuse_wait_desc COLLATE DATABASE_DEFAULT,
					log_mb		= ls.total_log_size_mb,
					used_mb		= ls.active_log_size_mb,
					vlf			= ls.total_vlf_count,
					file_count	= (SELECT COUNT(*) FROM sys.master_files AS f WHERE f.database_id = d.database_id AND f.type = 1)
			FROM	#db AS d
			JOIN	sys.databases AS sd ON sd.database_id = d.database_id
			CROSS APPLY sys.dm_db_log_stats(d.database_id) AS ls
		)
		INSERT #MaintQueue (DatabaseName, ObjectName, Action, Detail, Command)
		SELECT	db.database_name,
				f.name COLLATE DATABASE_DEFAULT,
				'SHRINK_LOG',
				N'log ' + CONVERT(NVARCHAR(20), CAST(db.log_mb AS DECIMAL(12,1))) + N' MB / used '
					+ CONVERT(NVARCHAR(20), CAST(db.used_mb AS DECIMAL(12,1))) + N' MB / VLF ' + CONVERT(NVARCHAR(10), db.vlf)
					+ N' / reuse_wait ' + db.reuse_wait
					+ N' / target ' + CONVERT(NVARCHAR(10), t.FileTargetMB) + N' MB'
					+ CASE WHEN s.Reason IS NOT NULL THEN N' / ' + s.Reason
						   WHEN db.reuse_wait = N'LOG_BACKUP' THEN N' / LOG_BACKUP 대기 - 로그 백업 후 다시 실행하면 더 줄 수 있음'
						   ELSE N'' END,
				IIF(s.Reason IS NULL,
					N'DBCC SHRINKFILE (N''' + REPLACE(f.name COLLATE DATABASE_DEFAULT, N'''', N'''''') + N''', '
					+ CONVERT(NVARCHAR(10), t.FileTargetMB) + N') WITH NO_INFOMSGS;', NULL)
		FROM	db
		JOIN	sys.master_files AS f ON f.database_id = db.database_id AND f.type = 1
		CROSS APPLY (SELECT FileTargetMB = CEILING(1.0 * @TargetSizeMB / NULLIF(db.file_count, 0))) AS t
		CROSS APPLY (SELECT Reason = CASE WHEN db.is_writable = 0 THEN N'쓰기 불가 DB'
										  WHEN db.reuse_wait NOT IN (N'NOTHING', N'CHECKPOINT', N'OLDEST_PAGE', N'LOG_BACKUP')
											   THEN N'로그 재사용 차단 - 원인부터 해결'
										  WHEN db.used_mb >= @TargetSizeMB THEN N'사용 중인 로그가 목표보다 큼'
										  ELSE NULL END) AS s
		WHERE	db.log_mb > @TargetSizeMB * (1 + @GrowthMarginPct / 100.0)
		ORDER BY db.database_name, f.file_id;

		IF NOT EXISTS (SELECT 1 FROM #MaintQueue)
			PRINT N'축소 대상 로그 파일이 없습니다 (모두 ' + CONVERT(NVARCHAR(10), @TargetSizeMB) + N' MB 의 '
				+ CONVERT(NVARCHAR(10), 100 + @GrowthMarginPct) + N'% 이하).';

		DECLARE @FailedCount INT, @Proc SYSNAME = OBJECT_NAME(@@PROCID);
		EXEC dbo.uspMaintRunQueue @Proc, @Execute, @TimeLimitMinutes, @StartTime, @FailedCount OUTPUT;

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
EXEC dbo.uspMaintLogFile N'USER_DATABASES'
EXEC dbo.uspMaintLogFile N'AdventureWorks2017', @TargetSizeMB = 256, @Execute = 1
*/
