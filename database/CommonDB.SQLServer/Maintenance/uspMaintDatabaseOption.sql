-- [Maintenance] 위험한 DB 옵션 교정
--   uspPerfInstanceConfig / uspPerfHealth 가 경고하는 DB 옵션을 권장값으로 되돌린다.
--     AUTO_SHRINK ON  → OFF        (@FixAutoShrink)     반복 축소/증가로 단편화·부하
--     AUTO_CLOSE  ON  → OFF        (@FixAutoClose)      연결마다 DB 열기/닫기, 계획 캐시 소실
--     PAGE_VERIFY ≠ CHECKSUM → CHECKSUM (@FixPageVerify) 손상 감지 (기존 페이지는 다음에 쓸 때부터 적용)
--     TARGET_RECOVERY_TIME = 0 → 60 SECONDS (@FixTargetRecoveryTime) 간접 체크포인트 (2016+ 기본값)
--   ※ 이미 권장값이면 명령을 만들지 않는다. 읽기 전용 DB 는 건너뛴다.
CREATE PROCEDURE [dbo].[uspMaintDatabaseOption]
	@Databases				NVARCHAR(MAX)	= NULL,		-- NULL = 현재 DB, 'ALL_DATABASES', 'USER_DATABASES', 'Db1,-Db2'
	@FixAutoShrink			BIT				= 1,
	@FixAutoClose			BIT				= 1,
	@FixPageVerify			BIT				= 1,
	@FixTargetRecoveryTime	BIT				= 0,
	@Execute				BIT				= 0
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

		INSERT #MaintQueue (DatabaseName, ObjectName, Action, Detail, Command)
		SELECT	l.database_name, o.OptionName, 'SET_OPTION',
				o.OptionName + N': ' + o.CurrentValue + N' → ' + o.NewValue + IIF(l.is_writable = 0, N' / 쓰기 불가 DB - 건너뜀', N''),
				IIF(l.is_writable = 0, NULL,
					N'ALTER DATABASE ' + QUOTENAME(l.database_name) + N' SET ' + o.OptionName + N' ' + o.NewValue + N' WITH NO_WAIT;')
		FROM	#db AS l
		JOIN	sys.databases AS d ON d.database_id = l.database_id
		CROSS APPLY (VALUES
			(N'AUTO_SHRINK', N'ON', N'OFF', IIF(@FixAutoShrink = 1 AND d.is_auto_shrink_on = 1, 1, 0)),
			(N'AUTO_CLOSE',  N'ON', N'OFF', IIF(@FixAutoClose  = 1 AND d.is_auto_close_on  = 1, 1, 0)),
			(N'PAGE_VERIFY', d.page_verify_option_desc COLLATE DATABASE_DEFAULT, N'CHECKSUM',
					IIF(@FixPageVerify = 1 AND d.page_verify_option <> 2, 1, 0)),
			(N'TARGET_RECOVERY_TIME', N'0 SECONDS', N'= 60 SECONDS',
					IIF(@FixTargetRecoveryTime = 1 AND d.target_recovery_time_in_seconds = 0 AND d.database_id <> 1, 1, 0))
		) AS o (OptionName, CurrentValue, NewValue, Needed)
		WHERE	o.Needed = 1
		ORDER BY l.database_name, o.OptionName;

		IF NOT EXISTS (SELECT 1 FROM #MaintQueue)
			PRINT N'교정할 옵션이 없습니다.';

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
EXEC dbo.uspMaintDatabaseOption N'ALL_DATABASES'
EXEC dbo.uspMaintDatabaseOption N'USER_DATABASES', @FixTargetRecoveryTime = 1, @Execute = 1
*/
