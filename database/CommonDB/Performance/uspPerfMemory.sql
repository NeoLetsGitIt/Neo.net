-- [Performance] 03 메모리 / 버퍼 풀 / 메모리 그랜트
--   "데이터가 메모리에 올라와 있는가, 그랜트를 기다리는가" 를 본다.
--   [수집]  A~F   : 프로세스 메모리 / 버퍼 풀 지표·PLE / 메모리 클럭 / DB별 점유 / 그랜트 / 메모리 압박 이력
--   [DRILL] D1~D5 : 객체별 버퍼 점유 / 핫 테이블 상주율 / 과대 그랜트 / 계획 캐시 구성 / 메모리 관련 대기
--   판독 기준
--     PLE 가 (max_server_memory_GB/4)*300 초 미만이고 계속 떨어짐   → 메모리 부족
--     memory_grants_pending > 0                                      → 즉시 조사
--   ※ [D1] 은 버퍼 풀 전체를 훑는다 (버퍼 ~20GB 에서 수 분). 피크에는 [D2] 를 쓸 것.
CREATE PROCEDURE [dbo].[uspPerfMemory]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB). [D1]/[D2] 대상
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
	@HotTableCount	INT				= 10,		-- [D2] 활동 상위 몇 개 테이블을 볼지
	@TableFilter	NVARCHAR(200)	= NULL		-- [D2] 테이블 이름 패턴 (예: N'Order%'). NULL = 활동 상위 자동 선정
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
	DECLARE @DbId INT = DB_ID(@DatabaseName);
	IF @DbId IS NULL
	BEGIN
		RAISERROR(N'점검 대상 DB 가 없습니다: %s', 16, 1, @DatabaseName);
		RETURN @ERROR_INVALID_PARAM;
	END

	-- 대상 DB 컨텍스트에서 실행할 동적 SQL (catalog view / DB_ID() / OBJECT_NAME() 이 대상 DB 기준이 된다)
	DECLARE @ExecInDB NVARCHAR(300) = QUOTENAME(@DatabaseName) + N'.sys.sp_executesql',
			@Sql		NVARCHAR(MAX);

	BEGIN TRY
		PRINT N'===== [03] 메모리 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 프로세스 메모리 총량 + 버퍼 풀 목표 대비 실제
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 프로세스 메모리 ===';
			SELECT	[section]				= N'A',
					physical_mem_gb			= CAST(pm.physical_memory_in_use_kb / 1048576.0 AS DECIMAL(10,2)),
					locked_pages_gb			= CAST(pm.locked_page_allocations_kb / 1048576.0 AS DECIMAL(10,2)),
					large_pages_gb			= CAST(pm.large_page_allocations_kb / 1048576.0 AS DECIMAL(10,2)),
					page_faults				= pm.page_fault_count,
					memory_utilization_pct	= pm.memory_utilization_percentage,
					available_commit_gb		= CAST(pm.available_commit_limit_kb / 1048576.0 AS DECIMAL(10,2)),
					process_low_mem			= pm.process_physical_memory_low,
					process_low_vm			= pm.process_virtual_memory_low
			FROM	sys.dm_os_process_memory AS pm;

			PRINT N'--- [A-2] 버퍼 풀 목표 대비 실제 ---';
			SELECT	[section]		= N'A-2',
					counter_name	= RTRIM(counter_name),
					value_mb		= cntr_value / 1024
			FROM	sys.dm_os_performance_counters
			WHERE	object_name LIKE N'%Memory Manager%'
			AND		counter_name IN (N'Total Server Memory (KB)', N'Target Server Memory (KB)',
									 N'Database Cache Memory (KB)', N'Free Memory (KB)',
									 N'Stolen Server Memory (KB)', N'Connection Memory (KB)',
									 N'Lock Memory (KB)', N'Optimizer Memory (KB)', N'SQL Cache Memory (KB)');
		END

		/*==========================================================================================
		  [B] 버퍼 풀 핵심 지표 - PLE / 그랜트 대기 / lazy write (NUMA 노드별)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] 버퍼 풀 지표 ===';
			SELECT	[section]		= N'B',
					node			= RTRIM(instance_name),
					counter_name	= RTRIM(counter_name),
					cntr_value
			FROM	sys.dm_os_performance_counters
			WHERE	counter_name IN (N'Page life expectancy', N'Memory Grants Pending', N'Memory Grants Outstanding',
									 N'Lazy writes/sec', N'Free list stalls/sec', N'Page reads/sec', N'Page writes/sec',
									 N'Checkpoint pages/sec', N'Buffer cache hit ratio', N'Buffer cache hit ratio base',
									 N'Target pages', N'Database pages')
			ORDER BY counter_name, instance_name;

			PRINT N'--- [B-2] PLE 판정 ---';
			SELECT	[section]		= N'B-2',
					ple_sec			= p.cntr_value,
					-- value_in_use 는 sql_variant 라 산술 전에 반드시 CAST 한다
					max_mem_gb		= CAST(CAST(c.value_in_use AS BIGINT) / 1024.0 AS DECIMAL(10,1)),
					ple_threshold	= CAST((CAST(c.value_in_use AS BIGINT) / 1024.0 / 4.0) * 300 AS BIGINT),
					verdict			= CASE WHEN p.cntr_value < (CAST(c.value_in_use AS BIGINT) / 1024.0 / 4.0) * 300
										   THEN N'!! PLE 낮음 → 버퍼 풀 압박'
										   ELSE N'OK' END
			FROM	sys.dm_os_performance_counters AS p
			CROSS JOIN sys.configurations AS c
			WHERE	p.counter_name LIKE N'Page life expectancy%'
			AND		p.object_name LIKE N'%Buffer Manager%'
			AND		c.name = N'max server memory (MB)';
		END

		/*==========================================================================================
		  [C] 메모리 클럭 상위 - CACHESTORE_SQLCP 가 크면 계획 캐시 오염,
		      MEMORYCLERK_SQLQERESERVATIONS 가 크면 실행용 그랜트가 메모리를 먹는 중이다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] 메모리 클럭 상위 15 ===';
			SELECT TOP (15)
					[section]		= N'C',
					clerk_name		= mc.type,
					pages_mb		= CAST(SUM(mc.pages_kb) / 1024.0 AS DECIMAL(12,1)),
					vm_reserved_mb	= CAST(SUM(mc.virtual_memory_reserved_kb) / 1024.0 AS DECIMAL(12,1)),
					vm_committed_mb	= CAST(SUM(mc.virtual_memory_committed_kb) / 1024.0 AS DECIMAL(12,1)),
					pct_of_total	= CAST(100.0 * SUM(mc.pages_kb) / NULLIF(SUM(SUM(mc.pages_kb)) OVER (), 0) AS DECIMAL(5,2))
			FROM	sys.dm_os_memory_clerks AS mc
			GROUP BY mc.type
			ORDER BY SUM(mc.pages_kb) DESC;
		END

		/*==========================================================================================
		  [D] 버퍼 풀의 DB별 점유 - 대상 DB 가 다른 DB 에 밀려나고 있지 않은지
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] 버퍼 풀 DB별 점유 ===';
			SELECT	[section]	= N'D',
					db_name		= CASE WHEN bd.database_id = 32767 THEN N'(ResourceDB)' ELSE DB_NAME(bd.database_id) END,
					cached_mb	= CAST(COUNT_BIG(*) * 8 / 1024.0 AS DECIMAL(12,1)),
					dirty_mb	= CAST(SUM(CASE WHEN bd.is_modified = 1 THEN 1 ELSE 0 END) * 8 / 1024.0 AS DECIMAL(12,1)),
					pct			= CAST(100.0 * COUNT_BIG(*) / NULLIF(SUM(COUNT_BIG(*)) OVER (), 0) AS DECIMAL(5,2))
			FROM	sys.dm_os_buffer_descriptors AS bd
			GROUP BY bd.database_id
			ORDER BY COUNT_BIG(*) DESC;
		END

		/*==========================================================================================
		  [E] 메모리 그랜트 현황 - 지금 그랜트를 들고 있거나 기다리는 쿼리
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] 현재 메모리 그랜트 ===';
			SELECT	[section]		= N'E',
					mg.session_id, mg.request_time, mg.grant_time,
					requested_mb	= CAST(mg.requested_memory_kb / 1024.0 AS DECIMAL(12,2)),
					granted_mb		= CAST(mg.granted_memory_kb / 1024.0 AS DECIMAL(12,2)),
					used_mb			= CAST(mg.used_memory_kb / 1024.0 AS DECIMAL(12,2)),
					max_used_mb		= CAST(mg.max_used_memory_kb / 1024.0 AS DECIMAL(12,2)),
					ideal_mb		= CAST(mg.ideal_memory_kb / 1024.0 AS DECIMAL(12,2)),
					mg.queue_id, mg.wait_order, mg.is_next_candidate,
					wait_ms			= mg.wait_time_ms,
					mg.dop,
					proc_name		= OBJECT_NAME(st.objectid, st.dbid),
					stmt			= SUBSTRING(st.text, 1, 400)
			FROM	sys.dm_exec_query_memory_grants AS mg
			OUTER APPLY sys.dm_exec_sql_text(mg.sql_handle) AS st
			ORDER BY mg.requested_memory_kb DESC;
		END

		/*==========================================================================================
		  [F] 메모리 압박 알림 이력 (링버퍼) - OS 가 메모리 부족을 통보한 기록
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'F') = 1
		BEGIN
			PRINT N'=== [F] 메모리 압박 알림 이력 (최근 20) ===';
			DECLARE @MsTicks BIGINT = (SELECT ms_ticks FROM sys.dm_os_sys_info);

			SELECT TOP (20)
					[section]		= N'F',
					event_time		= DATEADD(MS, -1 * (@MsTicks - r.timestamp), GETDATE()),
					notification	= x.rec.value('(ResourceMonitor/Notification)[1]', 'nvarchar(50)'),
					indicators_proc	= x.rec.value('(ResourceMonitor/IndicatorsProcess)[1]', 'int'),
					indicators_sys	= x.rec.value('(ResourceMonitor/IndicatorsSystem)[1]', 'int'),
					memory_ratio	= x.rec.value('(MemoryNode/MemoryUtilization)[1]', 'int'),
					available_pm_mb	= x.rec.value('(MemoryRecord/AvailablePhysicalMemory)[1]', 'bigint') / 1024
			FROM	sys.dm_os_ring_buffers AS r
			CROSS APPLY (SELECT CONVERT(XML, r.record).query('/Record/*')) AS x(rec)
			WHERE	r.ring_buffer_type = N'RING_BUFFER_RESOURCE_MONITOR'
			ORDER BY r.timestamp DESC;
		END

		/*==========================================================================================
		  [D1] 대상 DB 의 객체별 버퍼 풀 점유 - 핫 테이블이 온전히 상주하는지 (※ 무거움)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			PRINT N'=== [D1] DRILL: 대상 DB 객체별 버퍼 풀 점유 (상위 25) ===';
			SET @Sql = N'
			SELECT TOP (25)
					[section]	= N''D1'',
					object_name	= OBJECT_NAME(p.object_id),
					index_name	= ISNULL(i.name, N''(heap)''),
					i.type_desc,
					cached_mb	= CAST(COUNT_BIG(*) * 8 / 1024.0 AS DECIMAL(12,2)),
					dirty_mb	= CAST(SUM(CASE WHEN bd.is_modified = 1 THEN 1 ELSE 0 END) * 8 / 1024.0 AS DECIMAL(12,2)),
					pages		= COUNT_BIG(*)
			FROM	sys.dm_os_buffer_descriptors AS bd
			JOIN	sys.allocation_units AS au ON au.allocation_unit_id = bd.allocation_unit_id
			JOIN	sys.partitions AS p
					ON (au.type IN (1, 3) AND p.hobt_id = au.container_id)
					OR (au.type = 2       AND p.partition_id = au.container_id)
			LEFT JOIN sys.indexes AS i ON i.object_id = p.object_id AND i.index_id = p.index_id
			WHERE	bd.database_id = DB_ID()
			AND		OBJECTPROPERTY(p.object_id, ''IsUserTable'') = 1
			GROUP BY p.object_id, i.name, i.type_desc
			ORDER BY COUNT_BIG(*) DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [D2] 활동이 많은 테이블만 상주율 계산 - 읽기/쓰기 활동 상위 @HotTableCount 개 (또는 @TableFilter)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 활동 상위 테이블의 버퍼 상주율 ===';
			SET @Sql = N'
			;WITH tbl AS (
				SELECT TOP (@HotTableCount)
						os.object_id,
						tbl_name = QUOTENAME(OBJECT_SCHEMA_NAME(os.object_id)) + N''.'' + QUOTENAME(OBJECT_NAME(os.object_id))
				FROM	sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
				WHERE	OBJECTPROPERTY(os.object_id, ''IsUserTable'') = 1
				AND		(@TableFilter IS NULL OR OBJECT_NAME(os.object_id) LIKE @TableFilter)
				GROUP BY os.object_id
				ORDER BY SUM(os.leaf_insert_count + os.leaf_delete_count + os.leaf_update_count
							 + os.range_scan_count  + os.singleton_lookup_count) DESC
			),
			ondisk AS (
				SELECT	p.object_id, i.index_id, index_name = ISNULL(i.name, N''(heap)''),
						disk_mb = CAST(SUM(au.used_pages) * 8 / 1024.0 AS DECIMAL(12,2))
				FROM	sys.partitions AS p
				JOIN	sys.allocation_units AS au
						ON (au.type IN (1, 3) AND p.hobt_id = au.container_id)
						OR (au.type = 2       AND p.partition_id = au.container_id)
				JOIN	sys.indexes AS i ON i.object_id = p.object_id AND i.index_id = p.index_id
				WHERE	p.object_id IN (SELECT object_id FROM tbl)
				GROUP BY p.object_id, i.index_id, i.name
			),
			incache AS (
				SELECT	p.object_id, p.index_id, cached_mb = CAST(COUNT_BIG(*) * 8 / 1024.0 AS DECIMAL(12,2))
				FROM	sys.dm_os_buffer_descriptors AS bd
				JOIN	sys.allocation_units AS au ON au.allocation_unit_id = bd.allocation_unit_id
				JOIN	sys.partitions AS p
						ON (au.type IN (1, 3) AND p.hobt_id = au.container_id)
						OR (au.type = 2       AND p.partition_id = au.container_id)
				WHERE	bd.database_id = DB_ID()
				AND		p.object_id IN (SELECT object_id FROM tbl)
				GROUP BY p.object_id, p.index_id
			)
			SELECT	[section]	= N''D2'',
					tbl_name	= t.tbl_name,
					o.index_name,
					o.disk_mb,
					cached_mb	= ISNULL(c.cached_mb, 0),
					-- 아주 작은 인덱스는 반올림 때문에 100% 를 넘을 수 있어 자릿수를 넉넉히 잡는다
					cached_pct	= CAST(100.0 * ISNULL(c.cached_mb, 0) / NULLIF(o.disk_mb, 0) AS DECIMAL(9,1)),
					verdict		= CASE WHEN o.disk_mb > 0 AND ISNULL(c.cached_mb, 0) / o.disk_mb < 0.9
									   THEN N''!! 상주율 90% 미만 - 물리 읽기 발생 가능 (uspPerfIo 참조)'' ELSE N''OK'' END
			FROM	tbl AS t
			JOIN	ondisk AS o ON o.object_id = t.object_id
			LEFT JOIN incache AS c ON c.object_id = o.object_id AND c.index_id = o.index_id
			ORDER BY t.tbl_name, o.index_id;';
			EXEC @ExecInDB @Sql, N'@HotTableCount INT, @TableFilter NVARCHAR(200)',
					@HotTableCount = @HotTableCount, @TableFilter = @TableFilter;
		END

		/*==========================================================================================
		  [D3] 과대 그랜트 쿼리 - 요청한 메모리에 비해 실제로 거의 안 쓴 쿼리 (누적)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: 과대 메모리 그랜트 쿼리 (누적) ===';
			SELECT TOP (20)
					[section]		= N'D3',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					qs.execution_count,
					avg_grant_mb	= CAST(qs.total_grant_kb / 1024.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(12,2)),
					avg_used_mb		= CAST(qs.total_used_grant_kb / 1024.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(12,2)),
					max_grant_mb	= CAST(qs.max_grant_kb / 1024.0 AS DECIMAL(12,2)),
					max_used_mb		= CAST(qs.max_used_grant_kb / 1024.0 AS DECIMAL(12,2)),
					waste_pct		= CAST(100.0 * (qs.total_grant_kb - qs.total_used_grant_kb) / NULLIF(qs.total_grant_kb, 0) AS DECIMAL(5,1)),
					avg_spills		= qs.total_spills / NULLIF(qs.execution_count, 0),
					stmt			= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
										  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			WHERE	qs.total_grant_kb > 0
			ORDER BY (qs.total_grant_kb - qs.total_used_grant_kb) DESC;
		END

		/*==========================================================================================
		  [D4] 계획 캐시 구성 - 단발성(adhoc) 계획이 메모리를 먹는지
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 계획 캐시 구성 ===';
			SELECT	[section]		= N'D4',
					cp.objtype,
					plan_count		= COUNT_BIG(*),
					cache_mb		= CAST(SUM(CAST(cp.size_in_bytes AS BIGINT)) / 1048576.0 AS DECIMAL(12,1)),
					single_use		= SUM(CASE WHEN cp.usecounts = 1 THEN 1 ELSE 0 END),
					single_use_mb	= CAST(SUM(CASE WHEN cp.usecounts = 1 THEN CAST(cp.size_in_bytes AS BIGINT) ELSE 0 END) / 1048576.0 AS DECIMAL(12,1)),
					avg_usecount	= AVG(cp.usecounts * 1.0)
			FROM	sys.dm_exec_cached_plans AS cp
			GROUP BY cp.objtype
			ORDER BY SUM(CAST(cp.size_in_bytes AS BIGINT)) DESC;
		END

		/*==========================================================================================
		  [D5] 메모리 관련 대기 누적
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: 메모리 관련 대기 ===';
			SELECT	[section]	= N'D5',
					ws.wait_type,
					ws.waiting_tasks_count,
					wait_sec	= CAST(ws.wait_time_ms / 1000.0 AS DECIMAL(18,1)),
					avg_wait_ms	= CAST(1.0 * ws.wait_time_ms / NULLIF(ws.waiting_tasks_count, 0) AS DECIMAL(18,2)),
					max_wait_ms	= ws.max_wait_time_ms,
					meaning		= CASE ws.wait_type
									  WHEN N'RESOURCE_SEMAPHORE'				THEN N'메모리 그랜트 대기 - [D3] 확인'
									  WHEN N'RESOURCE_SEMAPHORE_QUERY_COMPILE'	THEN N'컴파일 메모리 대기 - uspPerfCpu [D4] 확인'
									  WHEN N'CMEMTHREAD'						THEN N'메모리 객체 경합 - 초고빈도 할당'
									  WHEN N'PAGEIOLATCH_SH'					THEN N'디스크에서 페이지 읽는 중 - uspPerfIo 확인'
									  WHEN N'PAGEIOLATCH_EX'					THEN N'쓰기용 페이지 읽는 중 - uspPerfIo 확인'
									  WHEN N'SOS_MEMORY_TOPLEVELBLOCKALLOCATOR'	THEN N'메모리 할당 경합'
									  ELSE N'' END
			FROM	sys.dm_os_wait_stats AS ws
			WHERE	ws.wait_type IN (N'RESOURCE_SEMAPHORE', N'RESOURCE_SEMAPHORE_QUERY_COMPILE',
									 N'CMEMTHREAD', N'PAGEIOLATCH_SH', N'PAGEIOLATCH_EX',
									 N'SOS_MEMORY_TOPLEVELBLOCKALLOCATOR', N'MEMORY_ALLOCATION_EXT')
			ORDER BY ws.wait_time_ms DESC;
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
EXEC dbo.uspPerfMemory N'AdventureWorks2017'
EXEC dbo.uspPerfMemory N'AdventureWorks2017', N'D2,D3,D4,D5', @HotTableCount = 5
EXEC dbo.uspPerfMemory N'AdventureWorks2017', N'D1'				-- 무거움
*/
