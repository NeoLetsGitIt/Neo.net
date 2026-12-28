-- [Maintenance] 복원 테스트
--   DB 마다 마지막 백업을 '{DB}_restore_test' 로 복원하고 DBCC CHECKDB 까지 돌린 뒤 지운다 (dbo.uspMaintRestore).
--   RESTORE VERIFYONLY 는 파일을 읽을 수 있는지만 본다. 백업으로 실제 되살릴 수 있는지는 복원해 봐야 안다.
--   한 DB 가 실패해도 다음 DB 를 계속하고, 하나라도 실패하면 마지막에 오류로 끝난다 (Agent 작업이 실패로 남도록).
--   결과셋: DB 마다 단계별 결과 1개씩, 마지막에 요약 1개. 단계별 기록은 dbo.LogMaintenance.
--   ※ 원본과 같은 크기의 디스크와 I/O 를 쓴다. 한가한 시간에 돌릴 것.
CREATE PROCEDURE [dbo].[uspMaintRestoreTest]
	@Databases			NVARCHAR(MAX)	= N'USER_DATABASES',
	@DataDirectory		NVARCHAR(1024)	= NULL,			-- NULL = 인스턴스 기본 데이터 경로
	@LogDirectory		NVARCHAR(1024)	= NULL,			-- NULL = 인스턴스 기본 로그 경로
	@Execute			BIT				= 0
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

	SET XACT_ABORT OFF;		-- DB 하나의 실패가 나머지를 끊지 않도록

	IF @Execute = 1 AND @@TRANCOUNT > 0
	BEGIN
		RAISERROR(N'트랜잭션 안에서는 실행할 수 없습니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	CREATE TABLE #db (database_name SYSNAME COLLATE DATABASE_DEFAULT, database_id INT, is_system BIT, is_read_only BIT, recovery_model NVARCHAR(60) COLLATE DATABASE_DEFAULT, is_writable BIT);
	INSERT #db EXEC dbo.uspMaintDatabaseList @Databases;
	DELETE #db WHERE is_system = 1 OR database_name LIKE N'%[_]restore[_]test';
	IF NOT EXISTS (SELECT 1 FROM #db)
	BEGIN
		RAISERROR(N'대상 DB 가 없습니다 (시스템 DB 는 제외): %s', 16, 1, @Databases);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		CREATE TABLE #result (database_name SYSNAME COLLATE DATABASE_DEFAULT PRIMARY KEY, status VARCHAR(20) COLLATE DATABASE_DEFAULT, duration_sec INT, error_message NVARCHAR(4000) COLLATE DATABASE_DEFAULT);

		DECLARE	@Db			SYSNAME,
				@Target		SYSNAME,
				@Rc			INT,
				@Started	DATETIME2(3),
				@Failed		INT;

		DECLARE cur CURSOR LOCAL STATIC FOR SELECT database_name FROM #db ORDER BY database_name;
		OPEN cur;
		FETCH NEXT FROM cur INTO @Db;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			SELECT @Target = LEFT(@Db, 115) + N'_restore_test', @Started = SYSDATETIME(), @Rc = NULL;
			BEGIN TRY
				EXEC @Rc = dbo.uspMaintRestore @Db, @Target, NULL, @DataDirectory, @LogDirectory, @CheckDb = 1, @DropAfter = 1, @Execute = @Execute;
				INSERT #result VALUES (@Db, CASE WHEN @Rc <> 0 THEN 'FAILED' WHEN @Execute = 1 THEN 'SUCCESS' ELSE 'PLANNED' END, DATEDIFF(SECOND, @Started, SYSDATETIME()), NULL);
			END TRY
			BEGIN CATCH
				IF XACT_STATE() <> 0 AND @INIT_TRANCOUNT = 0
					ROLLBACK;
				INSERT #result VALUES (@Db, 'FAILED', DATEDIFF(SECOND, @Started, SYSDATETIME()), ERROR_MESSAGE());
			END CATCH
			FETCH NEXT FROM cur INTO @Db;
		END
		CLOSE cur;
		DEALLOCATE cur;

		SELECT database_name, status, duration_sec, error_message FROM #result ORDER BY IIF(status = 'FAILED', 0, 1), database_name;

		SET @Failed = (SELECT COUNT(*) FROM #result WHERE status = 'FAILED');
		IF @Failed > 0
			RAISERROR(N'복원 테스트 %d 건이 실패했습니다. 마지막 결과셋을 확인하세요.', 16, 1, @Failed);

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
EXEC dbo.uspMaintRestoreTest													-- 계획만
EXEC dbo.uspMaintRestoreTest N'AdventureWorks2017', @Execute = 1
*/
