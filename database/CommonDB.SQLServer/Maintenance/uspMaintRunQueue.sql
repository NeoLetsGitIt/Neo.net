-- [Maintenance] 공통 실행 큐
--   uspMaint* 프로시저가 만든 #MaintQueue 를 처리한다. 호출하는 쪽은 아래 정의 그대로 #MaintQueue 를 만들어 채운다.
--     @Execute = 0 : 실행하지 않는다. Command 가 있으면 PLANNED, 없으면 SKIPPED (사유는 Detail)
--     @Execute = 1 : Seq 순서로 대상 DB 안에서 실행하고 dbo.LogMaintenance 에 1건씩 기록한다.
--                    한 건이 실패해도 다음 건을 계속한다. DependsOn 의 선행 작업이 SUCCESS 가 아니면 건너뛴다.
--                    @TimeLimitMinutes 를 넘기면 남은 작업은 시작하지 않고 TIMEOUT 으로 남긴다 (실행 중인 작업은 끊지 않음).
--   마지막에 #MaintQueue 를 결과셋으로 돌려주고, 실패 건수를 @FailedCount 로 넘긴다.
/*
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
*/
CREATE PROCEDURE [dbo].[uspMaintRunQueue]
	@ProcedureName		SYSNAME,					-- 로그에 남길 호출 프로시저 이름
	@Execute			BIT				= 0,		-- 0 = 계획만, 1 = 실행
	@TimeLimitMinutes	INT				= NULL,		-- 이 시간을 넘기면 남은 작업은 시작하지 않음. NULL = 제한 없음
	@StartTime			DATETIME2(3)	= NULL,		-- 시간 제한 기준 시각 (NULL = 지금)
	@FailedCount		INT				= 0 OUTPUT	-- 실패 건수
AS
BEGIN
	SET NOCOUNT ON;
	SET XACT_ABORT OFF;		-- 명령 1건의 오류가 큐 전체를 끊지 않도록

	--################################################
	DECLARE @INIT_TRANCOUNT			INT = @@TRANCOUNT,
	-- Declare Common Error Variable
			@ERROR_SQL_SUCCESS		INT = 0,
			@ERROR_SQL_EXCEPTION	INT = 1,
			@ERROR_INVALID_PARAM	INT = 2;
	--################################################

	SET @FailedCount = 0;
	SET @StartTime = ISNULL(@StartTime, SYSDATETIME());

	IF OBJECT_ID(N'tempdb..#MaintQueue') IS NULL
	BEGIN
		RAISERROR(N'#MaintQueue 가 없습니다. 호출하는 프로시저에서 먼저 만들어야 합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	IF @Execute = 1 AND @@TRANCOUNT > 0
	BEGIN
		RAISERROR(N'트랜잭션 안에서는 유지보수 명령을 실행할 수 없습니다 (BACKUP, ALTER DATABASE 등은 트랜잭션 밖이어야 함).', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		UPDATE #MaintQueue SET Status = N'SKIPPED' WHERE Status IS NULL AND Command IS NULL;

		IF @Execute = 0
			UPDATE #MaintQueue SET Status = N'PLANNED' WHERE Status IS NULL;
		ELSE
		BEGIN
			DECLARE	@RunId		UNIQUEIDENTIFIER = NEWID(),
					@Total		INT = (SELECT COUNT(*) FROM #MaintQueue WHERE Status IS NULL),
					@No			INT = 0,
					@Seq		INT,
					@Db			SYSNAME,
					@Object		NVARCHAR(512),
					@Action		VARCHAR(40),
					@Detail		NVARCHAR(4000),
					@Command	NVARCHAR(MAX),
					@DependsOn	INT,
					@ExecProc	NVARCHAR(300),
					@LogId		BIGINT,
					@Status		VARCHAR(20),
					@ErrNo		INT,
					@ErrMsg		NVARCHAR(4000),
					@Started	DATETIME2(3),
					@Msg		NVARCHAR(2000);

			WHILE 1 = 1
			BEGIN
				SELECT	TOP (1)
						@Seq = Seq, @Db = DatabaseName, @Object = ObjectName, @Action = Action,
						@Detail = Detail, @Command = Command, @DependsOn = DependsOn
				FROM	#MaintQueue
				WHERE	Status IS NULL
				ORDER BY Seq;

				IF @@ROWCOUNT = 0
					BREAK;

				SET @No += 1;

				-- 시간 제한
				IF @TimeLimitMinutes IS NOT NULL AND DATEDIFF(SECOND, @StartTime, SYSDATETIME()) >= @TimeLimitMinutes * 60
				BEGIN
					UPDATE	#MaintQueue
					SET		Status = N'TIMEOUT', ErrorMessage = N'시간 제한(' + CONVERT(NVARCHAR(10), @TimeLimitMinutes) + N'분) 초과로 시작하지 않음'
					WHERE	Status IS NULL;
					RAISERROR(N'시간 제한(%d분)을 넘겨 남은 작업을 시작하지 않습니다.', 0, 1, @TimeLimitMinutes) WITH NOWAIT;
					BREAK;
				END

				-- 선행 작업 실패
				IF @DependsOn IS NOT NULL
				AND EXISTS (SELECT 1 FROM #MaintQueue WHERE Seq = @DependsOn AND ISNULL(Status, N'') <> N'SUCCESS')
				BEGIN
					UPDATE	#MaintQueue
					SET		Status = N'SKIPPED', ErrorMessage = N'선행 작업(Seq ' + CONVERT(NVARCHAR(10), @DependsOn) + N')이 성공하지 않아 건너뜀'
					WHERE	Seq = @Seq;
					CONTINUE;
				END

				SET @Msg = N'[' + CONVERT(NVARCHAR(10), @No) + N'/' + CONVERT(NVARCHAR(10), @Total) + N'] '
						 + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' ' + @Db + N' ' + @Action + ISNULL(N' ' + @Object, N'');
				RAISERROR(N'%s', 0, 1, @Msg) WITH NOWAIT;

				SET @Started = SYSDATETIME();

				INSERT dbo.LogMaintenance (RunID, ProcedureName, DatabaseName, ObjectName, Action, Detail, Command, StartTime, Status)
				VALUES (@RunId, @ProcedureName, @Db, @Object, @Action, @Detail, @Command, @Started, N'RUNNING');
				SET @LogId = SCOPE_IDENTITY();

				SELECT @Status = N'SUCCESS', @ErrNo = NULL, @ErrMsg = NULL;

				IF ISNULL(CONVERT(NVARCHAR(60), DATABASEPROPERTYEX(@Db, 'Status')), N'') <> N'ONLINE'
					SELECT @Status = N'FAILED', @ErrNo = 50000, @ErrMsg = N'DB 가 ONLINE 상태가 아닙니다: ' + @Db;
				ELSE
				BEGIN
					BEGIN TRY
						SET @ExecProc = QUOTENAME(@Db) + N'.sys.sp_executesql';
						EXEC @ExecProc @Command;
					END TRY
					BEGIN CATCH
						IF XACT_STATE() <> 0 AND @@TRANCOUNT > @INIT_TRANCOUNT
							ROLLBACK;
						SELECT @Status = N'FAILED', @ErrNo = ERROR_NUMBER(), @ErrMsg = LEFT(ERROR_MESSAGE(), 4000);
						-- BACKUP/RESTORE/DBCC 는 원인 오류 뒤에 요약 오류(3013 등)를 던지고, CATCH 에는 마지막 것만 잡힌다
						IF @ErrNo IN (3013, 3271, 3201, 5069)
							SET @ErrMsg = LEFT(@ErrMsg + N' (원인 메시지는 SQL Server 에러로그 참고)', 4000);
					END CATCH
				END

				UPDATE	dbo.LogMaintenance
				SET		EndTime = SYSDATETIME(), Status = @Status, ErrorNumber = @ErrNo, ErrorMessage = @ErrMsg
				WHERE	MaintenanceLogID = @LogId;

				UPDATE	#MaintQueue
				SET		Status = @Status, StartTime = @Started, EndTime = SYSDATETIME(), ErrorNumber = @ErrNo, ErrorMessage = @ErrMsg
				WHERE	Seq = @Seq;

				IF @Status = N'FAILED'
					RAISERROR(N'    !! 실패 (%d) %s', 0, 1, @ErrNo, @ErrMsg) WITH NOWAIT;
			END
		END

		SELECT	@FailedCount = COUNT(*) FROM #MaintQueue WHERE Status = N'FAILED';

		SELECT	seq				= q.Seq,
				database_name	= q.DatabaseName,
				object_name		= q.ObjectName,
				action			= q.Action,
				status			= q.Status,
				duration_ms		= DATEDIFF(MILLISECOND, q.StartTime, q.EndTime),
				detail			= q.Detail,
				command			= q.Command,
				error_message	= q.ErrorMessage
		FROM	#MaintQueue AS q
		ORDER BY q.Seq;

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
