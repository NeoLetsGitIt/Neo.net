-- [Maintenance] 통계 갱신
--   변경량이 임계치를 넘은 통계만 골라 UPDATE STATISTICS 를 실행한다.
--     @ModificationPct = NULL : modification_counter > SQRT(1000 * rows)  (uspPerfStatistics [D4] 와 같은 기준)
--     @ModificationPct = n    : modification_counter >= rows * n / 100   (0 = 변경이 1건이라도 있으면)
--     @StaleDays = n          : 위 조건과 별개로, 변경이 있고 n 일 넘게 갱신되지 않은 통계도 포함
--   샘플링: @SamplePercent NULL = 기본 샘플링, 100 = FULLSCAN, 1~99 = SAMPLE n PERCENT / @Resample = 1 이면 RESAMPLE
--   ※ 통계 갱신은 관련 계획을 재컴파일시킨다. @Execute = 0 (기본) 이면 계획만 돌려준다.
CREATE PROCEDURE [dbo].[uspMaintStatistics]
	@Databases			NVARCHAR(MAX)	= NULL,			-- NULL = 현재 DB, 'USER_DATABASES', 'Db1,-Db2'
	@ModificationPct	DECIMAL(5,2)	= NULL,			-- NULL = SQRT(1000 * rows) 동적 임계치
	@StaleDays			INT				= NULL,			-- 변경이 있고 n 일 넘게 갱신 안 된 통계 포함
	@MinRows			BIGINT			= 0,			-- 이보다 작은 테이블은 제외
	@StatisticsType		VARCHAR(10)		= 'ALL',		-- ALL / INDEX / COLUMN
	@TableFilter		NVARCHAR(512)	= NULL,			-- 'schema.table' LIKE 패턴
	@SamplePercent		TINYINT			= NULL,			-- NULL = 기본, 100 = FULLSCAN, 1~99
	@Resample			BIT				= 0,			-- 1 = WITH RESAMPLE (마지막 샘플링 비율 재사용)
	@MaxDop				TINYINT			= NULL,			-- 2017+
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

	DECLARE	@StartTime	DATETIME2(3) = SYSDATETIME(),
			@Ver		INT = CAST(SERVERPROPERTY('ProductMajorVersion') AS INT);

	SET @StatisticsType = UPPER(@StatisticsType);
	IF @StatisticsType NOT IN ('ALL', 'INDEX', 'COLUMN')
	OR @ModificationPct NOT BETWEEN 0 AND 100 OR @SamplePercent NOT BETWEEN 1 AND 100
	OR @StaleDays < 0 OR @MaxDop > 64 OR (@MaxDop IS NOT NULL AND @Ver < 14)
	OR (@Resample = 1 AND @SamplePercent IS NOT NULL)
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. StatisticsType = ALL/INDEX/COLUMN, ModificationPct 0~100, SamplePercent 1~100 (Resample 과 동시 지정 불가), MaxDop 은 2017+', 16, 1);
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

		CREATE TABLE #st
		(
			DatabaseName	SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			SchemaName		SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			TableName		SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			StatName		SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			IsIndexStat		BIT				NOT NULL,
			[Rows]			BIGINT			NULL,
			Modifications	BIGINT			NULL,
			LastUpdated		DATETIME2(0)	NULL,
			Reason			NVARCHAR(100)	COLLATE DATABASE_DEFAULT NOT NULL
		);

		DECLARE @Sql NVARCHAR(MAX) = N'
		SELECT	DB_NAME(), sc.name, t.name, s.name,
				IIF(i.index_id IS NULL, 0, 1),
				ISNULL(sp.rows, tr.trows), sp.modification_counter, sp.last_updated,
				CASE WHEN sp.last_updated IS NULL THEN N''never updated''
					 WHEN (@ModificationPct IS NULL AND sp.modification_counter > SQRT(1000.0 * sp.rows))
					   OR (@ModificationPct IS NOT NULL AND sp.modification_counter >= sp.rows * @ModificationPct / 100.0
						   AND sp.modification_counter > 0)
						  THEN N''modified''
					 ELSE N''stale'' END
		FROM	sys.stats AS s
		JOIN	sys.tables AS t ON t.object_id = s.object_id AND t.is_ms_shipped = 0
		JOIN	sys.schemas AS sc ON sc.schema_id = t.schema_id
		LEFT JOIN sys.indexes AS i ON i.object_id = s.object_id AND i.index_id = s.stats_id AND s.auto_created = 0 AND s.user_created = 0
		OUTER APPLY sys.dm_db_stats_properties(s.object_id, s.stats_id) AS sp
		CROSS APPLY (SELECT trows = ISNULL(SUM(p.rows), 0) FROM sys.partitions AS p
					 WHERE p.object_id = s.object_id AND p.index_id IN (0, 1)) AS tr		-- 한 번도 만들어지지 않은 통계는 sp.rows 가 NULL
		WHERE	ISNULL(sp.rows, tr.trows) >= @MinRows
		AND		(@StatisticsType = ''ALL''
				 OR (@StatisticsType = ''INDEX''  AND i.index_id IS NOT NULL)
				 OR (@StatisticsType = ''COLUMN'' AND i.index_id IS NULL))
		AND		(@TableFilter IS NULL OR sc.name + N''.'' + t.name LIKE @TableFilter)
		AND		(   (sp.last_updated IS NULL AND tr.trows > 0)
				 OR (@ModificationPct IS NULL AND sp.modification_counter > SQRT(1000.0 * sp.rows))
				 OR (@ModificationPct IS NOT NULL AND sp.modification_counter >= sp.rows * @ModificationPct / 100.0 AND sp.modification_counter > 0)
				 OR (@StaleDays IS NOT NULL AND sp.modification_counter > 0 AND sp.last_updated < DATEADD(DAY, -@StaleDays, SYSDATETIME())));';

		DECLARE @Db SYSNAME, @ExecInDb NVARCHAR(300);
		DECLARE cur CURSOR LOCAL FAST_FORWARD FOR
			SELECT database_name FROM #db WHERE is_writable = 1 ORDER BY database_name;
		OPEN cur;
		FETCH NEXT FROM cur INTO @Db;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			SET @ExecInDb = QUOTENAME(@Db) + N'.sys.sp_executesql';
			INSERT #st
			EXEC @ExecInDb @Sql,
				N'@ModificationPct DECIMAL(5,2), @StaleDays INT, @MinRows BIGINT, @StatisticsType VARCHAR(10), @TableFilter NVARCHAR(512)',
				@ModificationPct, @StaleDays, @MinRows, @StatisticsType, @TableFilter;
			FETCH NEXT FROM cur INTO @Db;
		END
		CLOSE cur;
		DEALLOCATE cur;

		INSERT #MaintQueue (DatabaseName, Action, Detail)
		SELECT	database_name, 'SKIP', N'읽기 전용 / 쓰기 불가 DB'
		FROM	#db
		WHERE	is_writable = 0;

		DECLARE @With NVARCHAR(200) =
			STUFF(  CASE WHEN @Resample = 1 THEN N', RESAMPLE'
						 WHEN @SamplePercent = 100 THEN N', FULLSCAN'
						 WHEN @SamplePercent IS NOT NULL THEN N', SAMPLE ' + CONVERT(NVARCHAR(5), @SamplePercent) + N' PERCENT'
						 ELSE N'' END
				  + ISNULL(N', MAXDOP = ' + CONVERT(NVARCHAR(5), @MaxDop), N''), 1, 2, N'');

		INSERT #MaintQueue (DatabaseName, ObjectName, Action, Detail, Command)
		SELECT	s.DatabaseName,
				s.SchemaName + N'.' + s.TableName + N' (' + s.StatName + N')',
				'UPDATE_STATISTICS',
				s.Reason + N' / rows ' + ISNULL(CONVERT(NVARCHAR(20), s.[Rows]), N'?')
					+ N' / modified ' + ISNULL(CONVERT(NVARCHAR(20), s.Modifications), N'?')
					+ N' (' + ISNULL(CONVERT(NVARCHAR(20), CAST(100.0 * s.Modifications / NULLIF(s.[Rows], 0) AS DECIMAL(10,1))), N'-') + N'%)'
					+ N' / last ' + ISNULL(CONVERT(NVARCHAR(20), s.LastUpdated, 120), N'never')
					+ IIF(s.IsIndexStat = 1, N' / index', N' / column'),
				N'UPDATE STATISTICS ' + QUOTENAME(s.SchemaName) + N'.' + QUOTENAME(s.TableName) + N' (' + QUOTENAME(s.StatName) + N')'
					+ ISNULL(N' WITH ' + NULLIF(@With, N''), N'') + N';'
		FROM	#st AS s
		ORDER BY s.DatabaseName, s.[Rows] DESC, s.SchemaName, s.TableName, s.StatName;

		DECLARE @Cnt INT = (SELECT COUNT(*) FROM #st);
		PRINT N'대상 통계: ' + CONVERT(NVARCHAR(10), @Cnt)
			+ IIF(@Execute = 0, N'  ※ @Execute = 0 - 실행하지 않음', N'');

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
EXEC dbo.uspMaintStatistics N'AdventureWorks2017'
EXEC dbo.uspMaintStatistics N'USER_DATABASES', @ModificationPct = 10, @StaleDays = 30, @SamplePercent = 100
EXEC dbo.uspMaintStatistics N'AdventureWorks2017', @Execute = 1, @TimeLimitMinutes = 30
*/
