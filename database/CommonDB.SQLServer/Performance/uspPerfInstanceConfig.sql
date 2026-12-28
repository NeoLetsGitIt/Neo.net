-- [Performance] 01 인스턴스 기초 체력 / 구성
--   "설정이 워크로드에 맞는가" 를 본다. 부하를 주지 않으므로 라이브에서 언제든 실행 가능하다.
--   [수집]  A~G   : 개요 / 서버 설정 / DB 옵션 / 파일 / tempdb 균등성 / 트레이스 플래그 / 스케줄러
--   [DRILL] D1~D3 : 위험 설정 자동 판정 / IFI·메모리 모델 / 최근 자동증가 이벤트
CREATE PROCEDURE [dbo].[uspPerfInstanceConfig]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB). [C] 정렬 기준
	@Section		NVARCHAR(200)	= NULL		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1' (dbo.ufnPerfSectionEnabled)
AS
BEGIN
	SET NOCOUNT, XACT_ABORT ON;
	SET TRANSACTION ISOLATION LEVEL READ UNCOMMITTED;

	--################################################
	DECLARE @INIT_TRANCOUNT			INT = @@TRANCOUNT,
	-- Declare Common Error Variable
			@ERROR_SQL_SUCCESS		INT = 0,
			@ERROR_SQL_EXCEPTION	INT = 1,
			@ERROR_INVALID_PARAM	INT = 2;
	--################################################

	SET @DatabaseName = ISNULL(@DatabaseName, DB_NAME());
	IF DB_ID(@DatabaseName) IS NULL
	BEGIN
		RAISERROR(N'점검 대상 DB 가 없습니다: %s', 16, 1, @DatabaseName);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		PRINT N'===== [01] 인스턴스 구성 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 인스턴스 개요 - uptime_hours 가 짧으면 이후의 "누적" 통계는 그만큼의 구간만 담고 있다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 인스턴스 개요 ===';
			SELECT	[section]			= N'A',
					server_name			= @@SERVERNAME,
					product_version		= SERVERPROPERTY('ProductVersion'),
					product_level		= SERVERPROPERTY('ProductLevel'),
					edition				= SERVERPROPERTY('Edition'),
					start_time			= si.sqlserver_start_time,
					uptime_hours		= DATEDIFF(HOUR, si.sqlserver_start_time, GETDATE()),
					logical_cpu			= si.cpu_count,
					scheduler_count		= si.scheduler_count,
					numa_nodes			= si.numa_node_count,
					socket_count		= si.socket_count,
					cores_per_socket	= si.cores_per_socket,
					physical_memory_gb	= CAST(si.physical_memory_kb / 1048576.0 AS DECIMAL(10,1)),
					committed_target_gb	= CAST(si.committed_target_kb / 1048576.0 AS DECIMAL(10,1)),
					committed_gb		= CAST(si.committed_kb / 1048576.0 AS DECIMAL(10,1)),
					vm_type				= si.virtual_machine_type_desc,
					max_workers			= si.max_workers_count
			FROM	sys.dm_os_sys_info AS si;
		END

		/*==========================================================================================
		  [B] 서버 설정값 (sp_configure) - OLTP 워크로드에 영향이 큰 항목만
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] 주요 서버 설정 ===';
			SELECT	[section]	= N'B',
					c.name,
					configured	= c.value,
					running		= c.value_in_use,
					c.is_dynamic,
					c.description
			FROM	sys.configurations AS c
			WHERE	c.name IN (N'max server memory (MB)',		N'min server memory (MB)',
							   N'max degree of parallelism',	N'cost threshold for parallelism',
							   N'optimize for ad hoc workloads',N'max worker threads',
							   N'blocked process threshold (s)',N'priority boost',
							   N'lightweight pooling',			N'remote query timeout (s)',
							   N'backup compression default',	N'fill factor (%)',
							   N'recovery interval (min)',		N'clr enabled',
							   N'automatic soft-NUMA disabled',	N'tempdb metadata memory-optimized')
			ORDER BY c.name;
		END

		/*==========================================================================================
		  [C] 데이터베이스 옵션 - RCSI / 비동기 통계 / auto shrink·close / ADR / Query Store
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] DB 옵션 ===';
			SELECT	[section]				= N'C',
					d.name,
					d.state_desc,
					d.recovery_model_desc,
					compat_level			= d.compatibility_level,
					rcsi					= d.is_read_committed_snapshot_on,
					snapshot_iso			= d.snapshot_isolation_state_desc,
					auto_create_stats		= d.is_auto_create_stats_on,
					auto_update_stats		= d.is_auto_update_stats_on,
					auto_update_stats_async	= d.is_auto_update_stats_async_on,
					auto_close				= d.is_auto_close_on,
					auto_shrink				= d.is_auto_shrink_on,
					page_verify				= d.page_verify_option_desc,
					delayed_durability		= d.delayed_durability_desc,
					adr_enabled				= d.is_accelerated_database_recovery_on,
					qs_on					= d.is_query_store_on,
					log_reuse_wait			= d.log_reuse_wait_desc,
					d.create_date
			FROM	sys.databases AS d
			WHERE	d.database_id > 4
			OR		d.name = N'tempdb'
			ORDER BY IIF(d.name = @DatabaseName, 0, 1), d.name;
		END

		/*==========================================================================================
		  [D] 데이터/로그 파일 구성 + 자동증가 설정 - % 이거나 작은 단위면 증가마다 정지가 생긴다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] 파일 구성 / 자동증가 ===';
			SELECT	[section]		= N'D',
					db_name			= DB_NAME(mf.database_id),
					mf.file_id,
					mf.type_desc,
					logical_name	= mf.name,
					mf.physical_name,
					size_gb			= CAST(mf.size / 128.0 / 1024 AS DECIMAL(10,2)),
					max_size		= CASE mf.max_size WHEN -1 THEN N'UNLIMITED'
													   WHEN 268435456 THEN N'LOG 2TB'
										ELSE CAST(CAST(mf.max_size / 128.0 / 1024 AS DECIMAL(10,2)) AS NVARCHAR(20)) + N' GB' END,
					growth			= CASE mf.is_percent_growth WHEN 1 THEN CAST(mf.growth AS NVARCHAR(10)) + N' %'
										ELSE CAST(CAST(mf.growth / 128.0 AS DECIMAL(10,1)) AS NVARCHAR(20)) + N' MB' END,
					pct_growth		= mf.is_percent_growth
			FROM	sys.master_files AS mf
			WHERE	mf.database_id > 4
			OR		mf.database_id = 2
			ORDER BY DB_NAME(mf.database_id), mf.type_desc DESC, mf.file_id;
		END

		/*==========================================================================================
		  [E] tempdb 파일 균등성 - 파일 수가 부족하거나 크기가 다르면 할당 페이지 경합이 난다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] tempdb 파일 균등성 ===';
			DECLARE @CpuCount INT = (SELECT cpu_count FROM sys.dm_os_sys_info);

			SELECT	[section]		= N'E',
					file_count		= COUNT(*),
					logical_cpu		= @CpuCount,
					distinct_sizes	= COUNT(DISTINCT mf.size),
					distinct_growth	= COUNT(DISTINCT CAST(mf.growth AS NVARCHAR(10)) + CAST(mf.is_percent_growth AS NVARCHAR(1))),
					min_size_mb		= MIN(mf.size) / 128,
					max_size_mb		= MAX(mf.size) / 128,
					verdict			= CASE WHEN COUNT(DISTINCT mf.size) > 1 THEN N'!! 파일 크기 불균등 → 라운드로빈 깨짐'
										   WHEN COUNT(*) < IIF(@CpuCount >= 8, 8, @CpuCount) THEN N'!! 파일 수 부족'
										   ELSE N'OK' END
			FROM	sys.master_files AS mf
			WHERE	mf.database_id = 2 AND mf.type_desc = N'ROWS';
		END

		/*==========================================================================================
		  [F] 활성 트레이스 플래그
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'F') = 1
		BEGIN
			PRINT N'=== [F] 트레이스 플래그 ===';
			DBCC TRACESTATUS(-1) WITH NO_INFOMSGS;
		END

		/*==========================================================================================
		  [G] Resource Governor / 스케줄러 상태 - VISIBLE OFFLINE 이면 코어를 놀리고 있는 것이다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'G') = 1
		BEGIN
			PRINT N'=== [G] Resource Governor / 스케줄러 상태 ===';
			SELECT	[section]			= N'G',
					rg_enabled			= (SELECT is_enabled FROM sys.resource_governor_configuration),
					online_schedulers	= SUM(CASE WHEN s.status = N'VISIBLE ONLINE' THEN 1 ELSE 0 END),
					offline_schedulers	= SUM(CASE WHEN s.status LIKE N'%OFFLINE%' THEN 1 ELSE 0 END),
					hidden_schedulers	= SUM(CASE WHEN s.status LIKE N'HIDDEN%'   THEN 1 ELSE 0 END)
			FROM	sys.dm_os_schedulers AS s;
		END

		/*==========================================================================================
		  [D1] 위험 설정 자동 판정 - 행이 나오면 그게 곧 조치 목록이다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			PRINT N'=== [D1] DRILL: 위험 설정 판정 (행이 나오면 검토 대상) ===';
			-- value_in_use 는 sql_variant 라 산술/비교 전에 CAST 한다
			DECLARE @MaxMem BIGINT, @CostThreshold INT, @MaxDop INT, @AdHoc INT, @PriorityBoost INT;
			SELECT	@MaxMem			= (SELECT CAST(value_in_use AS BIGINT) FROM sys.configurations WHERE name = N'max server memory (MB)'),
					@CostThreshold	= (SELECT CAST(value_in_use AS INT) FROM sys.configurations WHERE name = N'cost threshold for parallelism'),
					@MaxDop			= (SELECT CAST(value_in_use AS INT) FROM sys.configurations WHERE name = N'max degree of parallelism'),
					@AdHoc			= (SELECT CAST(value_in_use AS INT) FROM sys.configurations WHERE name = N'optimize for ad hoc workloads'),
					@PriorityBoost	= (SELECT CAST(value_in_use AS INT) FROM sys.configurations WHERE name = N'priority boost');

			SELECT	[section] = N'D1', x.item, x.detail, x.risk
			FROM (
				SELECT	item	= N'max server memory',
						detail	= N'value_in_use = ' + CAST(@MaxMem AS NVARCHAR(20)),
						risk	= N'OS 에 메모리를 남기지 않으면 페이징 발생',
						hit		= IIF(@MaxMem > 2147483000, 1, 0)
				UNION ALL
				SELECT	N'cost threshold for parallelism',
						N'value_in_use = ' + CAST(@CostThreshold AS NVARCHAR(20)),
						N'기본값 5 는 짧은 OLTP 문장까지 병렬로 돌려 CXPACKET/CXCONSUMER 유발',
						IIF(@CostThreshold <= 5, 1, 0)
				UNION ALL
				SELECT	N'max degree of parallelism',
						N'value_in_use = ' + CAST(@MaxDop AS NVARCHAR(20)),
						N'0(무제한) 은 코어 많은 장비에서 짧은 SP 까지 병렬화될 수 있음',
						IIF(@MaxDop = 0 AND (SELECT cpu_count FROM sys.dm_os_sys_info) > 8, 1, 0)
				UNION ALL
				SELECT	N'optimize for ad hoc workloads',
						N'value_in_use = ' + CAST(@AdHoc AS NVARCHAR(20)),
						N'꺼져 있으면 단발성 쿼리가 계획 캐시를 오염시킴 (uspPerfQueryPlan [D5] 와 대조)',
						IIF(@AdHoc = 0, 1, 0)
				UNION ALL
				SELECT	N'priority boost',
						N'value_in_use = ' + CAST(@PriorityBoost AS NVARCHAR(20)),
						N'켜져 있으면 OS 스케줄링이 뒤틀림 - 반드시 0',
						IIF(@PriorityBoost = 1, 1, 0)
				UNION ALL
				SELECT	N'auto_shrink / auto_close',
						N'DB = ' + d.name,
						N'라이브에서 켜지면 단편화 · 재시작 지연',
						IIF(d.is_auto_shrink_on = 1 OR d.is_auto_close_on = 1, 1, 0)
				FROM	sys.databases AS d WHERE d.database_id > 4
				UNION ALL
				SELECT	N'auto_update_stats OFF',
						N'DB = ' + d.name,
						N'회전이 빠른 테이블은 통계가 즉시 낡는다 (uspPerfStatistics 참조)',
						IIF(d.is_auto_update_stats_on = 0, 1, 0)
				FROM	sys.databases AS d WHERE d.database_id > 4
				UNION ALL
				SELECT	N'percent 자동증가',
						N'DB = ' + DB_NAME(mf.database_id) + N' / file = ' + mf.name,
						N'% 증가는 파일이 커질수록 증가 단위가 커져 정지시간이 길어짐',
						IIF(mf.is_percent_growth = 1, 1, 0)
				FROM	sys.master_files AS mf WHERE mf.database_id > 4 OR mf.database_id = 2
				UNION ALL
				SELECT	N'자동증가 단위 과소',
						N'DB = ' + DB_NAME(mf.database_id) + N' / file = ' + mf.name
							+ N' / growth = ' + CAST(mf.growth / 128 AS NVARCHAR(10)) + N' MB',
						N'증가 단위가 64MB 미만이면 증가 이벤트가 잦아짐',
						IIF(mf.is_percent_growth = 0 AND mf.growth / 128 < 64, 1, 0)
				FROM	sys.master_files AS mf WHERE mf.database_id > 4 OR mf.database_id = 2
			) AS x
			WHERE	x.hit = 1
			UNION ALL
			SELECT	N'D1',
					N'로그 파일 2개 이상',
					N'DB = ' + DB_NAME(mf.database_id),
					N'로그는 순차 기록이라 여러 개여도 이득 없음'
			FROM	sys.master_files AS mf
			WHERE	mf.type_desc = N'LOG' AND mf.database_id > 4
			GROUP BY mf.database_id
			HAVING	COUNT(*) > 1;
		END

		/*==========================================================================================
		  [D2] Instant File Initialization / Lock Pages in Memory
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: IFI / 메모리 모델 ===';
			SELECT	[section]			= N'D2',
					ss.servicename,
					service_account		= ss.service_account,
					instant_file_init	= ss.instant_file_initialization_enabled,
					ss.startup_type_desc,
					ss.status_desc,
					memory_model		= (SELECT sql_memory_model_desc FROM sys.dm_os_sys_info)	-- LOCK_PAGES / LARGE_PAGES 이면 LPIM
			FROM	sys.dm_server_services AS ss
			WHERE	ss.servicename LIKE N'SQL Server (%';
		END

		/*==========================================================================================
		  [D3] 최근 파일 자동증가 이벤트 (기본 트레이스) - 기본 트레이스가 꺼져 있으면 비어 나온다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: 최근 파일 자동증가 이벤트 ===';
			DECLARE @TraceFile NVARCHAR(520);
			SELECT	@TraceFile = REVERSE(SUBSTRING(REVERSE(path), PATINDEX(N'%[\/]%', REVERSE(path)), 520)) + N'log.trc'
			FROM	sys.traces
			WHERE	is_default = 1;

			IF @TraceFile IS NOT NULL
				SELECT TOP (50)
						[section]	= N'D3',
						event_time	= t.StartTime,
						db_name		= DB_NAME(t.DatabaseID),
						t.FileName,
						event_kind	= CASE t.EventClass WHEN 92 THEN N'DataFileGrow' WHEN 93 THEN N'LogFileGrow' END,
						grow_ms		= t.Duration / 1000,
						grow_mb		= t.IntegerData * 8 / 1024
				FROM	sys.fn_trace_gettable(@TraceFile, DEFAULT) AS t
				WHERE	t.EventClass IN (92, 93)
				ORDER BY t.StartTime DESC;
			ELSE
				PRINT N'  (기본 트레이스 비활성 - 자동증가 이력 확인 불가)';
		END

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
EXEC dbo.uspPerfInstanceConfig N'AdventureWorks2017'				-- 수집 섹션 (A~G)
EXEC dbo.uspPerfInstanceConfig N'AdventureWorks2017', N'DRILL'		-- D1~D3
EXEC dbo.uspPerfInstanceConfig @Section = N'A,D1'
*/
