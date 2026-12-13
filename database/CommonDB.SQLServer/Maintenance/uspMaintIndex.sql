-- [Maintenance] 인덱스 조각화 정리 (REBUILD / REORGANIZE)
--   조각화율이 @FragmentationLow 이상인 인덱스(파티션 단위)를 골라
--     @FragmentationHigh 이상 → REBUILD,  그 사이 → REORGANIZE,  columnstore → 삭제 행 비율 기준 REORGANIZE
--   ONLINE 재구성이 안 되면(에디션 / XML·공간 인덱스 / text·ntext·image 열)
--     @OfflineAllowed = 1 → 오프라인 REBUILD,  0 → REORGANIZE 로 대체,  REORGANIZE 도 불가(ALLOW_PAGE_LOCKS = OFF) → SKIPPED
--   ※ REORGANIZE 는 통계를 갱신하지 않는다. 끝나고 dbo.uspMaintStatistics 를 이어서 실행할 것.
--   ※ @Execute = 0 (기본) 이면 실행하지 않고 계획만 돌려준다.
CREATE PROCEDURE [dbo].[uspMaintIndex]
	@Databases			NVARCHAR(MAX)	= NULL,			-- NULL = 현재 DB, 'USER_DATABASES', 'Db1,-Db2' (dbo.uspMaintDatabaseList)
	@FragmentationLow	DECIMAL(5,2)	= 5,			-- 이 미만은 그대로 둔다
	@FragmentationHigh	DECIMAL(5,2)	= 30,			-- 이 이상은 REBUILD
	@MinPageCount		BIGINT			= 1000,			-- 작은 인덱스는 조각화가 의미 없음
	@MaxPageCount		BIGINT			= NULL,			-- 이보다 큰 인덱스는 건너뜀 (별도 작업 시간에 처리). NULL = 제한 없음
	@TableFilter		NVARCHAR(512)	= NULL,			-- 'schema.table' LIKE 패턴. NULL = 전체
	@ScanMode			VARCHAR(10)		= 'LIMITED',	-- LIMITED / SAMPLED / DETAILED
	@Online				BIT				= 1,			-- 1 = 가능하면 ONLINE REBUILD
	@OfflineAllowed		BIT				= 0,			-- 1 = ONLINE 불가 시 오프라인 REBUILD 허용 (테이블 잠김)
	@Resumable			BIT				= 0,			-- 1 = RESUMABLE = ON (2017+, ONLINE, 파티션 단위 제외)
	@MaxDop				TINYINT			= NULL,
	@SortInTempdb		BIT				= 0,
	@FillFactor			TINYINT			= NULL,			-- NULL = 기존 값 유지 (파티션 단위 REBUILD 에는 적용 불가)
	@IncludeColumnstore	BIT				= 1,
	@Execute			BIT				= 0,			-- 0 = 계획만, 1 = 실행
	@TimeLimitMinutes	INT				= NULL			-- 이 시간을 넘기면 남은 작업은 시작하지 않음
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
			@Ver		INT = CAST(SERVERPROPERTY('ProductMajorVersion') AS INT),
			@CanOnline	BIT = IIF(CAST(SERVERPROPERTY('EngineEdition') AS INT) IN (3, 5, 8), 1, 0);

	SET @ScanMode = UPPER(@ScanMode);
	IF @FragmentationLow < 0 OR @FragmentationHigh > 100 OR @FragmentationHigh < @FragmentationLow
	OR @ScanMode NOT IN ('LIMITED', 'SAMPLED', 'DETAILED')
	OR @FillFactor NOT BETWEEN 1 AND 100 OR @MaxDop > 64 OR @MinPageCount < 0
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. 0 <= Low <= High <= 100, ScanMode = LIMITED/SAMPLED/DETAILED, FillFactor 1~100, MaxDop 0~64', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF @Resumable = 1 AND (@Ver < 14 OR @Online = 0)
	BEGIN
		RAISERROR(N'@Resumable = 1 은 SQL Server 2017 이상, @Online = 1 일 때만 쓸 수 있습니다.', 16, 1);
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

		CREATE TABLE #ix
		(
			DatabaseName	SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			SchemaName		SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			TableName		SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			IndexName		SYSNAME			COLLATE DATABASE_DEFAULT NOT NULL,
			IndexType		TINYINT			NOT NULL,
			PartitionNumber	INT				NOT NULL,
			PartitionCount	INT				NOT NULL,
			PageCount		BIGINT			NOT NULL,
			Fragmentation	DECIMAL(9,2)	NULL,
			AllowPageLocks	BIT				NOT NULL,
			OnlineCapable	BIT				NOT NULL,
			IsColumnstore	BIT				NOT NULL
		);

		DECLARE @Sql NVARCHAR(MAX) = N'
		SELECT	DB_NAME(), s.name, o.name, i.name, i.type, ps.partition_number, pc.cnt, ps.used_page_count,
				CASE WHEN i.type IN (5, 6) THEN cs.deleted_pct ELSE ips.frag END,
				i.allow_page_locks,
				CASE WHEN i.type IN (3, 4) THEN 0
					 WHEN EXISTS (SELECT 1 FROM sys.columns AS c
								  WHERE c.object_id = i.object_id AND c.system_type_id IN (34, 35, 99)
								  AND  (i.type = 1 OR EXISTS (SELECT 1 FROM sys.index_columns AS ic
															  WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
															  AND ic.column_id = c.column_id))) THEN 0
					 ELSE 1 END,
				IIF(i.type IN (5, 6), 1, 0)
		FROM	sys.indexes AS i
		JOIN	sys.objects AS o ON o.object_id = i.object_id AND o.type IN (''U'', ''V'') AND o.is_ms_shipped = 0
		JOIN	sys.schemas AS s ON s.schema_id = o.schema_id
		JOIN	sys.dm_db_partition_stats AS ps ON ps.object_id = i.object_id AND ps.index_id = i.index_id
		LEFT JOIN sys.tables AS t ON t.object_id = o.object_id
		CROSS APPLY (SELECT cnt = COUNT(*) FROM sys.partitions AS p WHERE p.object_id = i.object_id AND p.index_id = i.index_id) AS pc
		OUTER APPLY (SELECT frag = MAX(x.avg_fragmentation_in_percent)
					 FROM	sys.dm_db_index_physical_stats(DB_ID(), i.object_id, i.index_id, ps.partition_number, @ScanMode) AS x
					 WHERE	i.type IN (1, 2, 3, 4) AND x.alloc_unit_type_desc = N''IN_ROW_DATA'' AND x.index_level = 0) AS ips
		OUTER APPLY (SELECT deleted_pct = 100.0 * SUM(rg.deleted_rows) / NULLIF(SUM(rg.total_rows), 0)
					 FROM	sys.dm_db_column_store_row_group_physical_stats AS rg
					 WHERE	i.type IN (5, 6) AND rg.object_id = i.object_id AND rg.index_id = i.index_id
					 AND	rg.partition_number = ps.partition_number) AS cs
		WHERE	i.index_id > 0
		AND		i.is_disabled = 0
		AND		i.is_hypothetical = 0
		AND		ISNULL(t.is_memory_optimized, 0) = 0
		AND		ps.used_page_count >= @MinPageCount
		AND		(@IncludeColumnstore = 1 OR i.type NOT IN (5, 6))
		AND		(@TableFilter IS NULL OR s.name + N''.'' + o.name LIKE @TableFilter);';

		DECLARE @Db SYSNAME, @ExecInDb NVARCHAR(300);
		DECLARE cur CURSOR LOCAL FAST_FORWARD FOR
			SELECT database_name FROM #db WHERE is_writable = 1 ORDER BY database_name;
		OPEN cur;
		FETCH NEXT FROM cur INTO @Db;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			RAISERROR(N'조각화 조사: %s', 0, 1, @Db) WITH NOWAIT;
			SET @ExecInDb = QUOTENAME(@Db) + N'.sys.sp_executesql';
			INSERT #ix
			EXEC @ExecInDb @Sql,
				N'@ScanMode VARCHAR(10), @MinPageCount BIGINT, @IncludeColumnstore BIT, @TableFilter NVARCHAR(512)',
				@ScanMode, @MinPageCount, @IncludeColumnstore, @TableFilter;
			FETCH NEXT FROM cur INTO @Db;
		END
		CLOSE cur;
		DEALLOCATE cur;

		-- 읽기 전용 DB 는 건너뜀 사유만 남긴다
		INSERT #MaintQueue (DatabaseName, Action, Detail)
		SELECT	database_name, 'SKIP', N'읽기 전용 / 쓰기 불가 DB'
		FROM	#db
		WHERE	is_writable = 0;

		INSERT #MaintQueue (DatabaseName, ObjectName, Action, Detail, Command)
		SELECT	x.DatabaseName,
				x.SchemaName + N'.' + x.TableName + N'.' + x.IndexName + IIF(x.PartitionCount > 1, N' (p' + CONVERT(NVARCHAR(10), x.PartitionNumber) + N')', N''),
				a.Action,
				IIF(x.IsColumnstore = 1, N'deleted ', N'frag ') + CONVERT(NVARCHAR(20), x.Fragmentation) + N'% / '
					+ CONVERT(NVARCHAR(20), x.PageCount) + N' pages'
					+ CASE WHEN a.Action = 'SKIP' AND @MaxPageCount IS NOT NULL AND x.PageCount > @MaxPageCount
								THEN N' / @MaxPageCount 초과'
						   WHEN a.Action = 'SKIP'
								THEN N' / ONLINE 재구성 불가(' + o.Why + N') + ALLOW_PAGE_LOCKS = OFF 라 REORGANIZE 도 불가. @OfflineAllowed = 1 이면 오프라인 처리'
						   WHEN w.Want = 'REBUILD' AND a.Action = 'REORGANIZE'
								THEN N' / ONLINE 재구성 불가(' + o.Why + N') → REORGANIZE 로 대체'
						   WHEN a.Action = 'REBUILD_OFFLINE' AND @Online = 1
								THEN N' / ONLINE 재구성 불가(' + o.Why + N') → 오프라인 (테이블 잠금)'
						   WHEN x.IndexType IN (1, 2) AND x.AllowPageLocks = 0 AND w.Want = 'REBUILD' AND x.Fragmentation < @FragmentationHigh
								THEN N' / ALLOW_PAGE_LOCKS = OFF 라 REORGANIZE 대신 REBUILD'
						   ELSE N'' END,
				CASE a.Action
					WHEN 'SKIP' THEN NULL
					WHEN 'REORGANIZE' THEN
						N'ALTER INDEX ' + QUOTENAME(x.IndexName) + N' ON ' + QUOTENAME(x.SchemaName) + N'.' + QUOTENAME(x.TableName)
						+ N' REORGANIZE' + p.Part
						+ IIF(x.IsColumnstore = 1, N' WITH (COMPRESS_ALL_ROW_GROUPS = ON)', N'') + N';'
					ELSE
						N'ALTER INDEX ' + QUOTENAME(x.IndexName) + N' ON ' + QUOTENAME(x.SchemaName) + N'.' + QUOTENAME(x.TableName)
						+ N' REBUILD' + p.Part + N' WITH ('
						+ STUFF(
							  IIF(a.Action = 'REBUILD_ONLINE', N', ONLINE = ON', N', ONLINE = OFF')
							+ ISNULL(N', MAXDOP = ' + CONVERT(NVARCHAR(5), @MaxDop), N'')
							+ IIF(@SortInTempdb = 1 AND r.Res = 0, N', SORT_IN_TEMPDB = ON', N'')
							+ IIF(@FillFactor IS NOT NULL AND x.PartitionCount = 1, N', FILLFACTOR = ' + CONVERT(NVARCHAR(5), @FillFactor), N'')
							+ IIF(r.Res = 1, N', RESUMABLE = ON', N'')
						  , 1, 2, N'')
						+ N');'
				END
		FROM	#ix AS x
		CROSS APPLY (SELECT Want = CASE WHEN x.IsColumnstore = 1 THEN 'REORGANIZE'
										WHEN x.Fragmentation >= @FragmentationHigh THEN 'REBUILD'
										WHEN x.AllowPageLocks = 0 THEN 'REBUILD'
										ELSE 'REORGANIZE' END) AS w
		CROSS APPLY (SELECT Ok  = IIF(@CanOnline = 1 AND x.OnlineCapable = 1, 1, 0),
							Why = IIF(@CanOnline = 0, N'에디션', N'인덱스 유형 / LOB 열')) AS o
		CROSS APPLY (SELECT Action = CASE WHEN @MaxPageCount IS NOT NULL AND x.PageCount > @MaxPageCount THEN 'SKIP'
										  WHEN w.Want = 'REORGANIZE' THEN 'REORGANIZE'
										  WHEN @Online = 0 THEN 'REBUILD_OFFLINE'
										  WHEN o.Ok = 1 THEN 'REBUILD_ONLINE'
										  WHEN @OfflineAllowed = 1 THEN 'REBUILD_OFFLINE'
										  WHEN x.AllowPageLocks = 1 AND x.IndexType IN (1, 2) THEN 'REORGANIZE'
										  ELSE 'SKIP' END) AS a
		CROSS APPLY (SELECT Part = IIF(x.PartitionCount > 1, N' PARTITION = ' + CONVERT(NVARCHAR(10), x.PartitionNumber), N'')) AS p
		CROSS APPLY (SELECT Res = IIF(@Resumable = 1 AND a.Action = 'REBUILD_ONLINE' AND x.PartitionCount = 1, 1, 0)) AS r
		WHERE	x.Fragmentation >= @FragmentationLow
		ORDER BY x.DatabaseName, x.PageCount DESC;

		DECLARE @Cnt INT = (SELECT COUNT(*) FROM #MaintQueue WHERE Command IS NOT NULL),
				@Scanned INT = (SELECT COUNT(*) FROM #ix);
		PRINT N'대상 인덱스: ' + CONVERT(NVARCHAR(10), @Cnt)
			+ N' / 조사한 인덱스(파티션): ' + CONVERT(NVARCHAR(10), @Scanned)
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
EXEC dbo.uspMaintIndex N'AdventureWorks2017'											-- 계획만
EXEC dbo.uspMaintIndex N'USER_DATABASES', @FragmentationLow = 10, @MinPageCount = 100
EXEC dbo.uspMaintIndex N'AdventureWorks2017', @TableFilter = N'Sales.%', @Execute = 1, @TimeLimitMinutes = 60
*/
