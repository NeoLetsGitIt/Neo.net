-- [Maintenance] Query Store 정리
--   Query Store 가 켜진 DB 에서
--     (1) 강제 실패한 플랜 강제 해제   : is_forced_plan = 1 AND force_failure_count > 0            (@UnforceFailedPlans)
--     (2) 오래된 일회성 쿼리 삭제       : 임시(ad hoc) 쿼리 중 마지막 실행이 @StaleDays 일 이전이고
--                                        총 실행 횟수가 @StaleMaxExecutions 이하, 강제 플랜 없는 쿼리     (@StaleDays, 최대 @MaxRemoveCount 건/DB)
--     (3) READ_ONLY 로 떨어진 Query Store 를 READ_WRITE 로 복구                                    (@ReenableReadWrite)
--   ※ 전체 삭제(CLEAR ALL)는 하지 않는다 - uspPerfQueryStore [2] 템플릿 참고.
CREATE PROCEDURE [dbo].[uspMaintQueryStore]
	@Databases				NVARCHAR(MAX)	= NULL,		-- NULL = 현재 DB, 'USER_DATABASES', 'Db1,-Db2'
	@UnforceFailedPlans		BIT				= 1,
	@StaleDays				INT				= 30,		-- NULL = 오래된 쿼리 삭제 안 함
	@StaleMaxExecutions		INT				= 2,
	@MaxRemoveCount			INT				= 1000,		-- DB 당 최대 삭제 건수
	@ReenableReadWrite		BIT				= 1,
	@Execute				BIT				= 0,
	@TimeLimitMinutes		INT				= NULL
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

	IF @StaleDays < 1 OR @StaleMaxExecutions < 1 OR @MaxRemoveCount < 1
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. @StaleDays, @StaleMaxExecutions, @MaxRemoveCount 는 1 이상', 16, 1);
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

		CREATE TABLE #qs
		(
			Ord			INT				NOT NULL,
			ObjectName	NVARCHAR(512)	COLLATE DATABASE_DEFAULT NULL,
			Action		VARCHAR(40)		COLLATE DATABASE_DEFAULT NOT NULL,
			Detail		NVARCHAR(4000)	COLLATE DATABASE_DEFAULT NULL,
			Command		NVARCHAR(MAX)	COLLATE DATABASE_DEFAULT NULL
		);

		-- 대상 DB 안에서 실행. Query Store 상태 → 강제 실패 플랜 → 오래된 쿼리 → READ_WRITE 복구 순서
		DECLARE @Sql NVARCHAR(MAX) = N'
		DECLARE @Actual NVARCHAR(60), @Desired NVARCHAR(60), @Reason INT, @CurMb BIGINT, @MaxMb BIGINT;
		SELECT	@Actual = actual_state_desc, @Desired = desired_state_desc, @Reason = readonly_reason,
				@CurMb = current_storage_size_mb, @MaxMb = max_storage_size_mb
		FROM	sys.database_query_store_options;

		IF @Actual = N''OFF'' AND @Desired = N''OFF''
		BEGIN
			SELECT 0, NULL, ''SKIP'', N''Query Store 꺼짐'', NULL;
			RETURN;
		END

		IF @UnforceFailedPlans = 1
			SELECT	1, N''query '' + CONVERT(NVARCHAR(20), p.query_id) + N'' / plan '' + CONVERT(NVARCHAR(20), p.plan_id),
					''UNFORCE_PLAN'',
					N''force_failure_count '' + CONVERT(NVARCHAR(20), p.force_failure_count) + N'' / '' + p.last_force_failure_reason_desc,
					N''EXEC sys.sp_query_store_unforce_plan @query_id = '' + CONVERT(NVARCHAR(20), p.query_id)
						+ N'', @plan_id = '' + CONVERT(NVARCHAR(20), p.plan_id) + N'';''
			FROM	sys.query_store_plan AS p
			WHERE	p.is_forced_plan = 1 AND p.force_failure_count > 0;

		IF @StaleDays IS NOT NULL
			SELECT	TOP (@MaxRemoveCount)
					2, N''query '' + CONVERT(NVARCHAR(20), q.query_id),
					''REMOVE_QUERY'',
					N''executions '' + CONVERT(NVARCHAR(20), x.execs) + N'' / last '' + CONVERT(NVARCHAR(20), q.last_execution_time, 120),
					N''EXEC sys.sp_query_store_remove_query @query_id = '' + CONVERT(NVARCHAR(20), q.query_id) + N'';''
			FROM	sys.query_store_query AS q
			CROSS APPLY (SELECT execs = ISNULL(SUM(rs.count_executions), 0)
						 FROM	sys.query_store_plan AS p
						 JOIN	sys.query_store_runtime_stats AS rs ON rs.plan_id = p.plan_id
						 WHERE	p.query_id = q.query_id) AS x
			WHERE	q.object_id = 0
			AND		q.last_execution_time < DATEADD(DAY, -@StaleDays, SYSDATETIMEOFFSET())
			AND		x.execs <= @StaleMaxExecutions
			AND		NOT EXISTS (SELECT 1 FROM sys.query_store_plan AS p WHERE p.query_id = q.query_id AND p.is_forced_plan = 1)
			ORDER BY q.last_execution_time;

		IF @ReenableReadWrite = 1 AND @Actual = N''READ_ONLY'' AND @Desired = N''READ_WRITE''
			SELECT	3, NULL, ''QS_READ_WRITE'',
					N''readonly_reason '' + CONVERT(NVARCHAR(20), @Reason) + N'' / storage '' + CONVERT(NVARCHAR(20), @CurMb)
						+ N'' / '' + CONVERT(NVARCHAR(20), @MaxMb) + N'' MB''
						+ IIF(@CurMb >= @MaxMb, N'' / 용량 초과 - 정리 후에도 꽉 차 있으면 MAX_STORAGE_SIZE_MB 를 늘릴 것'', N''''),
					N''ALTER DATABASE CURRENT SET QUERY_STORE (OPERATION_MODE = READ_WRITE);'';';

		DECLARE @Db SYSNAME, @ExecInDb NVARCHAR(300);
		DECLARE cur CURSOR LOCAL FAST_FORWARD FOR
			SELECT database_name FROM #db WHERE is_writable = 1 ORDER BY database_name;
		OPEN cur;
		FETCH NEXT FROM cur INTO @Db;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			TRUNCATE TABLE #qs;
			SET @ExecInDb = QUOTENAME(@Db) + N'.sys.sp_executesql';
			INSERT #qs
			EXEC @ExecInDb @Sql,
				N'@UnforceFailedPlans BIT, @StaleDays INT, @StaleMaxExecutions INT, @MaxRemoveCount INT, @ReenableReadWrite BIT',
				@UnforceFailedPlans, @StaleDays, @StaleMaxExecutions, @MaxRemoveCount, @ReenableReadWrite;

			INSERT #MaintQueue (DatabaseName, ObjectName, Action, Detail, Command)
			SELECT @Db, ObjectName, Action, Detail, Command FROM #qs ORDER BY Ord, ObjectName;

			FETCH NEXT FROM cur INTO @Db;
		END
		CLOSE cur;
		DEALLOCATE cur;

		IF NOT EXISTS (SELECT 1 FROM #MaintQueue WHERE Command IS NOT NULL)
			PRINT N'정리할 항목이 없습니다.';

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
EXEC dbo.uspMaintQueryStore N'USER_DATABASES'
EXEC dbo.uspMaintQueryStore N'WideWorldImporters', @StaleDays = 7, @StaleMaxExecutions = 1, @Execute = 1
*/
