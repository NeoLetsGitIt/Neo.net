-- [Maintenance] 무결성 검사 (DBCC CHECKDB / CHECKALLOC / CHECKCATALOG)
--   DB 별로 DBCC 명령을 만든다. 손상이 발견되면 해당 건이 FAILED 가 되고 프로시저가 오류로 끝난다 (Agent 작업 실패로 이어짐).
--   @SkipCheckedWithinDays = n 이면 마지막 CHECKDB 성공(LastGoodCheckDbTime)이 n 일 이내인 DB 는 건너뛴다.
--   ※ 수리 옵션(REPAIR_*)은 만들지 않는다. 손상 시 복원 또는 수동 판단이 먼저다.
--   ※ CHECKDB 는 I/O·CPU 부하가 크다. 큰 DB 는 평일 @PhysicalOnly = 1, 주말 전체 검사로 나누는 것이 일반적이다.
CREATE PROCEDURE [dbo].[uspMaintIntegrityCheck]
	@Databases				NVARCHAR(MAX)	= NULL,			-- NULL = 현재 DB, 'ALL_DATABASES', 'USER_DATABASES', 'Db1,-Db2'
	@CheckCommand			VARCHAR(20)		= 'CHECKDB',	-- CHECKDB / CHECKALLOC / CHECKCATALOG
	@PhysicalOnly			BIT				= 0,			-- CHECKDB: 물리 구조만 (빠름)
	@DataPurity				BIT				= 0,			-- CHECKDB: 열 값 범위 검사 (PhysicalOnly 와 동시 불가)
	@ExtendedLogicalChecks	BIT				= 0,			-- CHECKDB: 인덱싱된 뷰/XML/공간 인덱스 논리 검사 (PhysicalOnly 와 동시 불가)
	@NoIndex				BIT				= 0,			-- CHECKDB: 비클러스터형 인덱스 검사 생략
	@TabLock				BIT				= 0,			-- 내부 스냅샷 대신 잠금 사용 (tempdb/스냅샷 공간이 부족할 때)
	@MaxDop					TINYINT			= NULL,
	@SkipCheckedWithinDays	INT				= NULL,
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

	SET @CheckCommand = UPPER(@CheckCommand);
	IF @CheckCommand NOT IN ('CHECKDB', 'CHECKALLOC', 'CHECKCATALOG')
	OR (@PhysicalOnly = 1 AND (@DataPurity = 1 OR @ExtendedLogicalChecks = 1))
	OR @MaxDop > 64 OR @SkipCheckedWithinDays < 0
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. CheckCommand = CHECKDB/CHECKALLOC/CHECKCATALOG, PhysicalOnly 는 DataPurity/ExtendedLogicalChecks 와 함께 쓸 수 없음', 16, 1);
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

		DECLARE @With NVARCHAR(400) = N' WITH NO_INFOMSGS'
			+ IIF(@CheckCommand <> 'CHECKCATALOG', N', ALL_ERRORMSGS', N'')
			+ IIF(@CheckCommand = 'CHECKDB' AND @PhysicalOnly = 1, N', PHYSICAL_ONLY', N'')
			+ IIF(@CheckCommand = 'CHECKDB' AND @DataPurity = 1, N', DATA_PURITY', N'')
			+ IIF(@CheckCommand = 'CHECKDB' AND @ExtendedLogicalChecks = 1, N', EXTENDED_LOGICAL_CHECKS', N'')
			+ IIF(@CheckCommand <> 'CHECKCATALOG' AND @TabLock = 1, N', TABLOCK', N'')
			+ IIF(@CheckCommand <> 'CHECKCATALOG', ISNULL(N', MAXDOP = ' + CONVERT(NVARCHAR(5), @MaxDop), N''), N'');

		INSERT #MaintQueue (DatabaseName, Action, Detail, Command)
		SELECT	d.database_name,
				@CheckCommand,
				N'last good CHECKDB: ' + ISNULL(CONVERT(NVARCHAR(20), g.LastGood, 120), N'unknown')
					+ ISNULL(N' (' + CONVERT(NVARCHAR(10), DATEDIFF(DAY, g.LastGood, SYSDATETIME())) + N' days)', N'')
					+ IIF(s.Skip = 1, N' / @SkipCheckedWithinDays 이내 - 건너뜀', N''),
				IIF(s.Skip = 1, NULL,
					N'DBCC ' + @CheckCommand + N'(N''' + REPLACE(d.database_name, N'''', N'''''') + N''''
					+ IIF(@CheckCommand = 'CHECKDB' AND @NoIndex = 1, N', NOINDEX', N'') + N')' + @With + N';')
		FROM	#db AS d
		CROSS APPLY (SELECT LastGood = NULLIF(TRY_CONVERT(DATETIME2(0), DATABASEPROPERTYEX(d.database_name, 'LastGoodCheckDbTime')),
											  '1900-01-01')) AS g
		CROSS APPLY (SELECT Skip = IIF(@SkipCheckedWithinDays IS NOT NULL
										AND g.LastGood >= DATEADD(DAY, -@SkipCheckedWithinDays, SYSDATETIME()), 1, 0)) AS s
		ORDER BY d.database_name;

		DECLARE @FailedCount INT, @Proc SYSNAME = OBJECT_NAME(@@PROCID);
		EXEC dbo.uspMaintRunQueue @Proc, @Execute, @TimeLimitMinutes, @StartTime, @FailedCount OUTPUT;

		IF @FailedCount > 0
			RAISERROR(N'%d 건이 실패했습니다 (손상 가능성). 결과셋 또는 dbo.LogMaintenance 를 확인하세요.', 16, 1, @FailedCount);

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
EXEC dbo.uspMaintIntegrityCheck N'ALL_DATABASES'
EXEC dbo.uspMaintIntegrityCheck N'USER_DATABASES', @PhysicalOnly = 1, @SkipCheckedWithinDays = 6, @Execute = 1
EXEC dbo.uspMaintIntegrityCheck N'AdventureWorks2017', @CheckCommand = 'CHECKCATALOG', @Execute = 1
*/
