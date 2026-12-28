-- [Monitor] 성능 지표 수집 → dbo.LogPerfMetric 저장
--   대기 / 파일 I/O / 쿼리 / 카운터의 누적값을 지난번 수집(dbo.PerfMetricState)과 비교해 그 사이의 증가분을 남긴다.
--   uspPerfSnapshotDelta 와 달리 기다리지 않는다. 처음 한 번은 기준값만 저장하고 지표는 다음 수집부터 쌓인다.
--   SQL Server 가 다시 시작됐거나 누적값이 줄었으면(캐시 축출, 통계 초기화) 지금 누적값을 증가분으로 본다.
--   ※ 두 수집 사이에 캐시에서 빠진 쿼리는 그 구간의 실행이 누락될 수 있다.
CREATE PROCEDURE [dbo].[uspMonCollectPerf]
	@TopQueries		INT		= 30		-- 구간에서 경과 시간이 큰 쿼리 몇 개를 남길지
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

	IF ISNULL(@TopQueries, 0) < 1
	BEGIN
		RAISERROR(N'@TopQueries 는 1 이상이어야 합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		DECLARE	@Now		DATETIME2(3) = SYSDATETIME(),
				@Started	DATETIME2(3) = (SELECT sqlserver_start_time FROM sys.dm_os_sys_info),
				@Last		DATETIME2(3),
				@Elapsed	DECIMAL(18,3),
				@Saved		INT = 0;

		CREATE TABLE #now
		(
			Category	VARCHAR(10)		COLLATE DATABASE_DEFAULT NOT NULL,
			MetricName	NVARCHAR(300)	COLLATE DATABASE_DEFAULT NOT NULL,
			MetricCount	BIGINT			NOT NULL,
			TimeMs		BIGINT			NOT NULL,
			Amount		BIGINT			NOT NULL,
			PRIMARY KEY (Category, MetricName)
		);

		INSERT #now VALUES ('SNAPSHOT', N'SNAPSHOT', 1, 0, 0);

		INSERT	#now
		SELECT	'WAIT', ws.wait_type, ws.waiting_tasks_count, ws.wait_time_ms, ws.signal_wait_time_ms
		FROM	sys.dm_os_wait_stats AS ws
		WHERE	ws.wait_time_ms > 0
		AND		ws.wait_type COLLATE DATABASE_DEFAULT NOT IN (SELECT wait_type FROM dbo.ufnPerfIgnoredWaitTypes());

		INSERT	#now
		SELECT	'IO', DB_NAME(vf.database_id) + N' / ' + mf.name + N' / ' + x.direction, x.ios, x.stall_ms, x.bytes
		FROM	sys.dm_io_virtual_file_stats(NULL, NULL) AS vf
		JOIN	sys.master_files AS mf ON mf.database_id = vf.database_id AND mf.file_id = vf.file_id
		CROSS APPLY (VALUES (N'READ',  vf.num_of_reads,  vf.io_stall_read_ms,  vf.num_of_bytes_read),
							(N'WRITE', vf.num_of_writes, vf.io_stall_write_ms, vf.num_of_bytes_written)) AS x(direction, ios, stall_ms, bytes)
		WHERE	x.ios > 0
		AND		DB_NAME(vf.database_id) IS NOT NULL;

		INSERT	#now
		SELECT	'QUERY', CONVERT(NVARCHAR(20), qs.query_hash, 1),
				SUM(qs.execution_count), SUM(qs.total_elapsed_time) / 1000, SUM(qs.total_worker_time) / 1000
		FROM	sys.dm_exec_query_stats AS qs
		WHERE	qs.query_hash <> 0x0000000000000000
		GROUP BY qs.query_hash;

		-- COUNTER 는 이름이 /sec 여도 누적값이다
		INSERT	#now
		SELECT	c.category, c.name,
				IIF(c.category = 'COUNTER', MAX(pc.cntr_value), 1), 0,
				IIF(c.category = 'GAUGE', MAX(pc.cntr_value), 0)
		FROM	(VALUES ('COUNTER', N'Batch Requests/sec'), ('COUNTER', N'SQL Compilations/sec'), ('COUNTER', N'Transactions/sec'),
						('COUNTER', N'Lock Waits/sec'), ('COUNTER', N'Number of Deadlocks/sec'), ('COUNTER', N'Page reads/sec'),
						('COUNTER', N'Page writes/sec'), ('COUNTER', N'Log Bytes Flushed/sec'),
						('GAUGE', N'Page life expectancy'), ('GAUGE', N'Memory Grants Pending'),
						('GAUGE', N'Processes blocked'), ('GAUGE', N'User Connections')) AS c(category, name)
		JOIN	sys.dm_os_performance_counters AS pc
				ON	RTRIM(pc.counter_name) COLLATE DATABASE_DEFAULT = c.name COLLATE DATABASE_DEFAULT
				AND	RTRIM(pc.instance_name) IN (N'', N'_Total')
		GROUP BY c.category, c.name;

		BEGIN TRAN;

		-- 동시에 두 번 수집하면 증가분이 겹치므로 끝날 때까지 잠근다
		SELECT	@Last = MAX(CollectTime) FROM dbo.PerfMetricState WITH (TABLOCKX, HOLDLOCK) WHERE Category = 'SNAPSHOT';

		IF @Last IS NOT NULL AND @Last < @Now
		BEGIN
			SET @Elapsed = CAST(DATEDIFF_BIG(MILLISECOND, IIF(@Started > @Last, @Started, @Last), @Now) / 1000.0 AS DECIMAL(18,3));

			;WITH d AS (
				SELECT	n.Category, n.MetricName,
						MetricCount	= n.MetricCount - IIF(r.is_reset = 1, 0, s.MetricCount),
						TimeMs		= n.TimeMs      - IIF(r.is_reset = 1, 0, s.TimeMs),
						Amount		= n.Amount      - IIF(r.is_reset = 1, 0, s.Amount)
				FROM	#now AS n
				LEFT JOIN dbo.PerfMetricState AS s ON s.Category = n.Category AND s.MetricName = n.MetricName
				CROSS APPLY (SELECT is_reset = IIF(s.Category IS NULL OR n.Category IN ('SNAPSHOT', 'GAUGE') OR @Started > @Last
													OR n.MetricCount < s.MetricCount OR n.TimeMs < s.TimeMs OR n.Amount < s.Amount, 1, 0)) AS r
			),
			k AS (
				SELECT	d.*, rn = ROW_NUMBER() OVER (PARTITION BY d.Category ORDER BY d.TimeMs DESC)
				FROM	d
				WHERE	d.Category IN ('SNAPSHOT', 'GAUGE', 'COUNTER')
				OR		d.MetricCount > 0
				OR		d.TimeMs > 0
			)
			INSERT	dbo.LogPerfMetric (CollectTime, ElapsedSec, Category, MetricName, MetricCount, TimeMs, Amount, Detail)
			SELECT	@Now, @Elapsed, k.Category, k.MetricName, k.MetricCount, k.TimeMs, k.Amount, q.stmt
			FROM	k
			OUTER APPLY (
				SELECT TOP (1)
						stmt = LEFT(SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
									(CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
										  ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1), 1000)
				FROM	sys.dm_exec_query_stats AS qs
				CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
				WHERE	k.Category = 'QUERY'
				AND		qs.query_hash = CONVERT(BINARY(8), k.MetricName, 1)
			) AS q
			WHERE	k.Category <> 'QUERY' OR k.rn <= @TopQueries;
			SET @Saved = @@ROWCOUNT;
		END

		IF @Last IS NULL OR @Last < @Now
		BEGIN
			DELETE FROM dbo.PerfMetricState;
			INSERT	dbo.PerfMetricState (Category, MetricName, CollectTime, MetricCount, TimeMs, Amount)
			SELECT	Category, MetricName, @Now, MetricCount, TimeMs, Amount
			FROM	#now;
		END

		COMMIT;

		SELECT	collect_time = @Now, elapsed_sec = @Elapsed, saved_rows = @Saved,
				note = IIF(@Last IS NULL, N'처음 수집 - 기준값만 저장', N'');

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
EXEC dbo.uspMonCollectPerf
SELECT TOP (100) * FROM dbo.LogPerfMetric ORDER BY PerfMetricID DESC
*/
