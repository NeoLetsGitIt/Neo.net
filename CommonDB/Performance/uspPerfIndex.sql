-- [Performance] 08 인덱스 / 테이블 구조
--   "찾는 비용" 과 "유지하는 비용" 의 균형을 본다. 결론은 "추가" 보다 "제거 / INCLUDE 조정" 인 경우가 많다.
--   [수집]  A~F   : 테이블 크기 / 인덱스 정의·사용 / 운영통계 / 미사용·중복 / 누락 제안 / 단편화(LIMITED)
--   [DRILL] D1~D6 : Key Lookup 유발 / Scan 유발 / 페이지 분할·고스트 / 핫 페이지 경합 / 인덱스를 쓰는 계획 / 테이블 참조 SP
--   ※ 인덱스를 지우기 전에는 [D5] 로 그 인덱스를 쓰는 계획이 없는지, [D6] 으로 회귀 대상 SP 를 확인한다.
--   ※ [F] 는 LIMITED 모드라도 대형 DB 에서는 시간이 걸린다. [D1]/[D2] 는 계획 XML 을 파싱한다 (상위 200).
CREATE PROCEDURE [dbo].[uspPerfIndex]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB)
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
	@MinActivity	BIGINT			= 100000,	-- [B] 이 횟수(seek+scan+update) 미만의 인덱스는 제외 (0 = 전부)
	@TableFilter	NVARCHAR(200)	= NULL,		-- [B] 테이블 이름 패턴. 주면 @MinActivity 를 무시하고 그 테이블만
	@IndexName		SYSNAME			= NULL,		-- [D5] 대상 인덱스. NULL = 잠금/래치 대기가 가장 큰 인덱스 자동
	@Table			NVARCHAR(300)	= NULL		-- [D6] 대상 테이블 (예: N'dbo.Orders'). NULL = 활동 최다 테이블 자동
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

	DECLARE @ExecInDB NVARCHAR(300) = QUOTENAME(@DatabaseName) + N'.sys.sp_executesql',
			@Sql		NVARCHAR(MAX);

	BEGIN TRY
		PRINT N'===== [08] 인덱스 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 테이블 크기 / 행수 - 데이터가 몰린 곳, 인덱스가 데이터보다 크지 않은지
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 테이블 크기 상위 30 ===';
			SET @Sql = N'
			SELECT TOP (30)
					[section]	= N''A'',
					table_name	= OBJECT_SCHEMA_NAME(p.object_id) + N''.'' + OBJECT_NAME(p.object_id),
					row_count	= SUM(CASE WHEN p.index_id IN (0, 1) AND a.type = 1 THEN p.rows ELSE 0 END),
					total_mb	= CAST(SUM(a.total_pages) * 8 / 1024.0 AS DECIMAL(12,2)),
					used_mb		= CAST(SUM(a.used_pages) * 8 / 1024.0 AS DECIMAL(12,2)),
					data_mb		= CAST(SUM(CASE WHEN p.index_id IN (0, 1) THEN a.data_pages ELSE 0 END) * 8 / 1024.0 AS DECIMAL(12,2)),
					index_mb	= CAST((SUM(a.used_pages) - SUM(CASE WHEN p.index_id IN (0, 1) THEN a.data_pages ELSE 0 END))
									   * 8 / 1024.0 AS DECIMAL(12,2)),
					index_count	= (SELECT COUNT(*) FROM sys.indexes i2 WHERE i2.object_id = p.object_id AND i2.index_id > 0),
					lock_escal	= MAX(t.lock_escalation_desc)
			FROM	sys.partitions AS p
			JOIN	sys.allocation_units AS a
				  ON (a.type IN (1, 3) AND p.hobt_id = a.container_id)
				  OR (a.type = 2       AND p.partition_id = a.container_id)
			JOIN	sys.tables AS t ON t.object_id = p.object_id
			GROUP BY p.object_id
			ORDER BY SUM(a.total_pages) DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [B] 인덱스 정의 + 사용 카운터
		      user_seeks 대비 user_scans 가 크면 선두 컬럼을 못 쓰는 조건이 있다.
		      user_lookups > 0 이면 Key Lookup = INCLUDE 누락. user_updates 만 크면 유지비만 내는 인덱스.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] 인덱스 정의 / 사용 카운터 ===';
			SET @Sql = N'
			SELECT	[section]	= N''B'',
					table_name	= OBJECT_SCHEMA_NAME(i.object_id) + N''.'' + OBJECT_NAME(i.object_id),
					index_name	= ISNULL(i.name, N''(heap)''),
					i.index_id,
					i.type_desc,
					i.is_unique,
					i.is_primary_key,
					i.fill_factor,
					key_cols	= SUBSTRING((SELECT N'','' + c.name + CASE WHEN ic.is_descending_key = 1 THEN N'' DESC'' ELSE N'''' END
											 FROM sys.index_columns ic
											 JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
											 WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
											 AND   ic.is_included_column = 0
											 ORDER BY ic.key_ordinal FOR XML PATH('''')), 2, 4000),
					incl_cols	= SUBSTRING((SELECT N'','' + c.name
											 FROM sys.index_columns ic
											 JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
											 WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
											 AND   ic.is_included_column = 1
											 ORDER BY c.name FOR XML PATH('''')), 2, 4000),
					us.user_seeks, us.user_scans, us.user_lookups, us.user_updates,
					read_write_ratio = CAST(1.0 * (ISNULL(us.user_seeks, 0) + ISNULL(us.user_scans, 0) + ISNULL(us.user_lookups, 0))
											/ NULLIF(us.user_updates, 0) AS DECIMAL(18,2)),
					us.last_user_seek, us.last_user_scan, us.last_user_update,
					rows_now	= (SELECT SUM(p.rows) FROM sys.partitions p
								   WHERE p.object_id = i.object_id AND p.index_id = i.index_id),
					size_mb		= (SELECT CAST(SUM(a.used_pages) * 8 / 1024.0 AS DECIMAL(12,2))
								   FROM sys.partitions p
								   JOIN sys.allocation_units a
										ON (a.type IN (1,3) AND p.hobt_id = a.container_id)
										OR (a.type = 2 AND p.partition_id = a.container_id)
								   WHERE p.object_id = i.object_id AND p.index_id = i.index_id)
			FROM	sys.indexes AS i
			LEFT JOIN sys.dm_db_index_usage_stats AS us
				   ON us.object_id = i.object_id AND us.index_id = i.index_id AND us.database_id = DB_ID()
			WHERE	OBJECTPROPERTY(i.object_id, ''IsUserTable'') = 1
			AND		(@TableFilter IS NULL OR OBJECT_NAME(i.object_id) LIKE @TableFilter)
			AND		(@TableFilter IS NOT NULL
				  OR ISNULL(us.user_seeks, 0) + ISNULL(us.user_scans, 0) + ISNULL(us.user_updates, 0) >= @MinActivity)
			ORDER BY table_name, i.index_id;';
			EXEC @ExecInDB @Sql, N'@MinActivity BIGINT, @TableFilter NVARCHAR(200)',
					@MinActivity = @MinActivity, @TableFilter = @TableFilter;
		END

		/*==========================================================================================
		  [C] 인덱스 운영 통계 - 잠금 / 래치 / 스캔 유형 / 분할. 경합 지점을 특정하는 데 가장 유용하다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] 인덱스 운영 통계 (활동 있는 것만) ===';
			SET @Sql = N'
			SELECT	[section]			= N''C'',
					table_name			= OBJECT_SCHEMA_NAME(os.object_id) + N''.'' + OBJECT_NAME(os.object_id),
					index_name			= ISNULL(i.name, N''(heap)''),
					i.type_desc,
					range_scans			= os.range_scan_count,
					singleton_lookups	= os.singleton_lookup_count,
					leaf_inserts		= os.leaf_insert_count,
					leaf_deletes		= os.leaf_delete_count,
					leaf_updates		= os.leaf_update_count,
					leaf_ghosts			= os.leaf_ghost_count,
					nonleaf_inserts		= os.nonleaf_insert_count,
					page_splits_alloc	= os.leaf_allocation_count,			-- 리프 페이지 할당(분할 근사)
					nonleaf_alloc		= os.nonleaf_allocation_count,
					row_lock_waits		= os.row_lock_wait_count,
					row_lock_wait_ms	= os.row_lock_wait_in_ms,
					avg_row_lock_ms		= CAST(1.0 * os.row_lock_wait_in_ms / NULLIF(os.row_lock_wait_count, 0) AS DECIMAL(12,2)),
					page_lock_waits		= os.page_lock_wait_count,
					page_lock_wait_ms	= os.page_lock_wait_in_ms,
					page_latch_waits	= os.page_latch_wait_count,
					page_latch_wait_ms	= os.page_latch_wait_in_ms,			-- 핫 페이지 경합 (메모리 내)
					page_io_latch_ms	= os.page_io_latch_wait_in_ms,		-- 디스크 대기
					lock_escal_attempt	= os.index_lock_promotion_attempt_count
			FROM	sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
			JOIN	sys.indexes AS i ON i.object_id = os.object_id AND i.index_id = os.index_id
			WHERE	OBJECTPROPERTY(os.object_id, ''IsUserTable'') = 1
			AND		(os.range_scan_count + os.singleton_lookup_count + os.leaf_insert_count + os.leaf_delete_count) > 0
			ORDER BY os.row_lock_wait_in_ms + os.page_latch_wait_in_ms DESC,
					 os.range_scan_count + os.singleton_lookup_count DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [D] 미사용 / 중복 인덱스 - 유지비만 내고 있는 것들
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D-1] 미사용 인덱스 (읽기 0, 쓰기만 발생) ===';
			SET @Sql = N'
			SELECT	[section]	= N''D-1'',
					table_name	= OBJECT_SCHEMA_NAME(i.object_id) + N''.'' + OBJECT_NAME(i.object_id),
					index_name	= i.name,
					i.type_desc,
					reads		= ISNULL(us.user_seeks, 0) + ISNULL(us.user_scans, 0) + ISNULL(us.user_lookups, 0),
					writes		= ISNULL(us.user_updates, 0),
					size_mb		= (SELECT CAST(SUM(a.used_pages) * 8 / 1024.0 AS DECIMAL(12,2))
								   FROM sys.partitions p
								   JOIN sys.allocation_units a
										ON (a.type IN (1,3) AND p.hobt_id = a.container_id)
										OR (a.type = 2 AND p.partition_id = a.container_id)
								   WHERE p.object_id = i.object_id AND p.index_id = i.index_id),
					us.last_user_update,
					note		= N''읽기 0 - 인스턴스 가동시간(uspPerfInstanceConfig [A]) 확인 후 제거 검토''
			FROM	sys.indexes AS i
			LEFT JOIN sys.dm_db_index_usage_stats AS us
				   ON us.object_id = i.object_id AND us.index_id = i.index_id AND us.database_id = DB_ID()
			WHERE	OBJECTPROPERTY(i.object_id, ''IsUserTable'') = 1
			AND		i.type_desc = N''NONCLUSTERED''
			AND		i.is_primary_key = 0
			AND		i.is_unique_constraint = 0
			AND		ISNULL(us.user_seeks, 0) + ISNULL(us.user_scans, 0) + ISNULL(us.user_lookups, 0) = 0
			ORDER BY ISNULL(us.user_updates, 0) DESC;';
			EXEC @ExecInDB @Sql;

			PRINT N'=== [D-2] 중복 / 포함관계 인덱스 (선두 키가 같은 것) ===';
			SET @Sql = N'
			;WITH idx AS (
				SELECT	i.object_id, i.index_id, i.name, i.type_desc, i.is_unique,
						key_cols	= SUBSTRING((SELECT N'','' + c.name
												 FROM sys.index_columns ic
												 JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
												 WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
												 AND   ic.is_included_column = 0
												 ORDER BY ic.key_ordinal FOR XML PATH('''')), 2, 4000),
						first_col	= (SELECT TOP (1) c.name
									   FROM sys.index_columns ic
									   JOIN sys.columns c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
									   WHERE ic.object_id = i.object_id AND ic.index_id = i.index_id
									   AND   ic.is_included_column = 0
									   ORDER BY ic.key_ordinal)
				FROM	sys.indexes AS i
				WHERE	OBJECTPROPERTY(i.object_id, ''IsUserTable'') = 1
				AND		i.index_id > 0
			)
			SELECT	[section]	= N''D-2'',
					table_name	= OBJECT_SCHEMA_NAME(a.object_id) + N''.'' + OBJECT_NAME(a.object_id),
					index_a		= a.name, keys_a = a.key_cols, type_a = a.type_desc,
					index_b		= b.name, keys_b = b.key_cols, type_b = b.type_desc,
					relation	= CASE WHEN a.key_cols = b.key_cols THEN N''완전 중복''
									   WHEN b.key_cols LIKE a.key_cols + N'',%'' THEN N''A 가 B 의 앞부분 (A 제거 후보)''
									   WHEN a.key_cols LIKE b.key_cols + N'',%'' THEN N''B 가 A 의 앞부분 (B 제거 후보)''
									   ELSE N''선두 컬럼 동일'' END
			FROM	idx AS a
			JOIN	idx AS b
				  ON b.object_id = a.object_id
				 AND b.index_id > a.index_id
				 AND b.first_col = a.first_col
			ORDER BY table_name, a.name;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [E] 누락 인덱스 제안 - 참고용. 그대로 만들지 말 것 (쓰기가 많은 핫 테이블은 오히려 악화될 수 있다).
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] 누락 인덱스 제안 (참고) ===';
			SELECT TOP (20)
					[section]		= N'E',
					table_name		= mid.statement,
					impact_score	= CAST(migs.avg_total_user_cost * migs.avg_user_impact * (migs.user_seeks + migs.user_scans) AS DECIMAL(18,2)),
					migs.user_seeks, migs.user_scans,
					avg_user_impact	= migs.avg_user_impact,
					avg_total_cost	= CAST(migs.avg_total_user_cost AS DECIMAL(18,4)),
					equality_cols	= mid.equality_columns,
					inequality_cols	= mid.inequality_columns,
					included_cols	= mid.included_columns,
					migs.last_user_seek,
					ddl_hint		= N'CREATE INDEX IX_' + OBJECT_NAME(mid.object_id, mid.database_id) + N'_?? ON '
									  + mid.statement + N' ('
									  + ISNULL(mid.equality_columns, N'')
									  + CASE WHEN mid.equality_columns IS NOT NULL AND mid.inequality_columns IS NOT NULL THEN N',' ELSE N'' END
									  + ISNULL(mid.inequality_columns, N'') + N')'
									  + ISNULL(N' INCLUDE (' + mid.included_columns + N')', N'')
			FROM	sys.dm_db_missing_index_groups AS mig
			JOIN	sys.dm_db_missing_index_group_stats AS migs ON migs.group_handle = mig.index_group_handle
			JOIN	sys.dm_db_missing_index_details AS mid ON mid.index_handle = mig.index_handle
			WHERE	mid.database_id = @DbId
			ORDER BY migs.avg_total_user_cost * migs.avg_user_impact * (migs.user_seeks + migs.user_scans) DESC;
		END

		/*==========================================================================================
		  [F] 단편화 - LIMITED 모드, 페이지 1000 이상만. DETAILED / SAMPLED 는 라이브에서 돌리지 말 것.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'F') = 1
		BEGIN
			PRINT N'=== [F] 단편화 (LIMITED, 페이지 1000 이상만) ===';
			SET @Sql = N'
			SELECT	[section]		= N''F'',
					table_name		= OBJECT_SCHEMA_NAME(ps.object_id) + N''.'' + OBJECT_NAME(ps.object_id),
					index_name		= ISNULL(i.name, N''(heap)''),
					i.type_desc,
					ps.partition_number,
					page_count		= ps.page_count,
					size_mb			= CAST(ps.page_count * 8 / 1024.0 AS DECIMAL(12,2)),
					frag_pct		= CAST(ps.avg_fragmentation_in_percent AS DECIMAL(5,2)),
					frag_count		= ps.fragment_count,
					avg_frag_size	= CAST(ps.avg_fragment_size_in_pages AS DECIMAL(12,2)),
					i.fill_factor,
					action_hint		= CASE WHEN ps.avg_fragmentation_in_percent > 30 THEN N''REBUILD 검토 (ONLINE 필수)''
										   WHEN ps.avg_fragmentation_in_percent > 10 THEN N''REORGANIZE 검토''
										   ELSE N''-'' END
			FROM	sys.dm_db_index_physical_stats(DB_ID(), NULL, NULL, NULL, N''LIMITED'') AS ps
			JOIN	sys.indexes AS i ON i.object_id = ps.object_id AND i.index_id = ps.index_id
			WHERE	ps.page_count > 1000
			AND		ps.alloc_unit_type_desc = N''IN_ROW_DATA''
			AND		OBJECTPROPERTY(ps.object_id, ''IsUserTable'') = 1
			ORDER BY ps.avg_fragmentation_in_percent DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [D1] Key Lookup 을 유발하는 쿼리 - lookup_index / output_cols 가 곧 "INCLUDE 에 추가할 컬럼" 이다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			PRINT N'=== [D1] DRILL: Key Lookup 유발 쿼리 ===';
			;WITH XMLNAMESPACES (DEFAULT 'http://schemas.microsoft.com/sqlserver/2004/07/showplan')
			, p AS (
				SELECT TOP (200) qs.plan_handle, qs.sql_handle, qs.statement_start_offset, qs.statement_end_offset,
						qs.execution_count, qs.total_elapsed_time, qs.total_logical_reads
				FROM	sys.dm_exec_query_stats AS qs
				ORDER BY qs.total_logical_reads DESC
			)
			SELECT	[section]		= N'D1',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					p.execution_count,
					avg_logical_rd	= p.total_logical_reads / NULLIF(p.execution_count, 0),
					lookup_table	= n.value('(./IndexScan/Object/@Table)[1]', 'nvarchar(200)'),
					lookup_index	= n.value('(./IndexScan/Object/@Index)[1]', 'nvarchar(200)'),
					est_rows		= n.value('(@EstimateRows)[1]', 'float'),
					output_cols		= STUFF((SELECT N',' + oc.value('(@Column)[1]', 'nvarchar(128)')
											 FROM n.nodes('./OutputList/ColumnReference') AS o(oc)
											 FOR XML PATH('')), 1, 1, N''),
					stmt			= SUBSTRING(st.text, p.statement_start_offset / 2 + 1,
										  (CASE WHEN p.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE p.statement_end_offset END - p.statement_start_offset) / 2 + 1)
			FROM	p
			CROSS APPLY sys.dm_exec_sql_text(p.sql_handle) AS st
			CROSS APPLY sys.dm_exec_query_plan(p.plan_handle) AS qp
			CROSS APPLY qp.query_plan.nodes('//RelOp[@PhysicalOp="Key Lookup"]') AS r(n)
			WHERE	st.dbid = @DbId
			ORDER BY p.total_logical_reads DESC;
		END

		/*==========================================================================================
		  [D2] Scan 을 유발하는 쿼리 - [B] 에서 user_scans 가 큰 인덱스의 원인
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: Scan 유발 쿼리 ===';
			;WITH XMLNAMESPACES (DEFAULT 'http://schemas.microsoft.com/sqlserver/2004/07/showplan')
			, p AS (
				SELECT TOP (200) qs.plan_handle, qs.sql_handle, qs.statement_start_offset, qs.statement_end_offset,
						qs.execution_count, qs.total_elapsed_time, qs.total_logical_reads
				FROM	sys.dm_exec_query_stats AS qs
				ORDER BY qs.total_logical_reads DESC
			)
			SELECT	[section]		= N'D2',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					p.execution_count,
					avg_logical_rd	= p.total_logical_reads / NULLIF(p.execution_count, 0),
					physical_op		= n.value('(@PhysicalOp)[1]', 'nvarchar(100)'),
					scan_table		= n.value('(./IndexScan/Object/@Table)[1]', 'nvarchar(200)'),
					scan_index		= n.value('(./IndexScan/Object/@Index)[1]', 'nvarchar(200)'),
					est_rows		= n.value('(@EstimateRows)[1]', 'float'),
					stmt			= SUBSTRING(st.text, p.statement_start_offset / 2 + 1,
										  (CASE WHEN p.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE p.statement_end_offset END - p.statement_start_offset) / 2 + 1)
			FROM	p
			CROSS APPLY sys.dm_exec_sql_text(p.sql_handle) AS st
			CROSS APPLY sys.dm_exec_query_plan(p.plan_handle) AS qp
			CROSS APPLY qp.query_plan.nodes('//RelOp[@PhysicalOp="Clustered Index Scan" or @PhysicalOp="Index Scan" or @PhysicalOp="Table Scan"]') AS r(n)
			WHERE	st.dbid = @DbId
			ORDER BY p.total_logical_reads DESC;
		END

		/*==========================================================================================
		  [D3] 페이지 분할 / 고스트 레코드 - leaf_ghost_count 가 계속 크면 고스트 정리가 못 따라가는 것이다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: 페이지 분할 / 고스트 레코드 ===';
			SET @Sql = N'
			SELECT	[section]			= N''D3'',
					table_name			= OBJECT_SCHEMA_NAME(os.object_id) + N''.'' + OBJECT_NAME(os.object_id),
					index_name			= ISNULL(i.name, N''(heap)''),
					leaf_inserts		= os.leaf_insert_count,
					leaf_deletes		= os.leaf_delete_count,
					leaf_ghosts			= os.leaf_ghost_count,
					version_ghosts		= os.version_generated_inrow + os.version_generated_offrow,
					leaf_page_alloc		= os.leaf_allocation_count,
					nonleaf_page_alloc	= os.nonleaf_allocation_count,
					split_per_insert	= CAST(1.0 * os.leaf_allocation_count / NULLIF(os.leaf_insert_count, 0) AS DECIMAL(12,4)),
					page_latch_wait_ms	= os.page_latch_wait_in_ms,
					note				= CASE WHEN os.leaf_ghost_count > 10000 THEN N''!! 고스트 누적 - 정리 지연''
											   WHEN 1.0 * os.leaf_allocation_count / NULLIF(os.leaf_insert_count, 0) > 0.01
													THEN N''분할 빈번 - fill factor / 키 순서 검토''
											   ELSE N''OK'' END
			FROM	sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
			JOIN	sys.indexes AS i ON i.object_id = os.object_id AND i.index_id = os.index_id
			WHERE	OBJECTPROPERTY(os.object_id, ''IsUserTable'') = 1
			AND		(os.leaf_insert_count > 0 OR os.leaf_ghost_count > 0)
			ORDER BY os.leaf_ghost_count DESC, os.leaf_allocation_count DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [D4] 핫 페이지 경합 - PAGELATCH 대기가 몰리는 인덱스 (순차 증가 키의 마지막 페이지 삽입 경합)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 페이지 래치 경합 인덱스 ===';
			SET @Sql = N'
			SELECT	[section]			= N''D4'',
					table_name			= OBJECT_SCHEMA_NAME(os.object_id) + N''.'' + OBJECT_NAME(os.object_id),
					index_name			= ISNULL(i.name, N''(heap)''),
					page_latch_waits	= os.page_latch_wait_count,
					page_latch_wait_ms	= os.page_latch_wait_in_ms,
					avg_latch_ms		= CAST(1.0 * os.page_latch_wait_in_ms / NULLIF(os.page_latch_wait_count, 0) AS DECIMAL(12,3)),
					leaf_inserts		= os.leaf_insert_count,
					row_lock_wait_ms	= os.row_lock_wait_in_ms
			FROM	sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
			JOIN	sys.indexes AS i ON i.object_id = os.object_id AND i.index_id = os.index_id
			WHERE	OBJECTPROPERTY(os.object_id, ''IsUserTable'') = 1
			AND		os.page_latch_wait_in_ms > 0
			ORDER BY os.page_latch_wait_in_ms DESC;';
			EXEC @ExecInDB @Sql;

			PRINT N'--- [D4-2] 지금 PAGELATCH 를 기다리는 세션과 그 페이지 ---';
			SELECT	[section]	= N'D4-2',
					wt.session_id, wt.wait_type, wait_ms = wt.wait_duration_ms,
					db_file_page = wt.resource_description,
					proc_name	= OBJECT_NAME(st.objectid, st.dbid),
					stmt		= SUBSTRING(st.text, 1, 300)
			FROM	sys.dm_os_waiting_tasks AS wt
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = wt.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	wt.wait_type LIKE N'PAGELATCH%'
			ORDER BY wt.wait_duration_ms DESC;
		END

		/*==========================================================================================
		  [D5] 특정 인덱스를 실제로 사용하는 캐시 계획 - 인덱스를 지우기 전 반드시 확인한다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: 특정 인덱스를 쓰는 캐시 계획 ===';

			IF @IndexName IS NULL
			BEGIN
				SET @Sql = N'
				SELECT TOP (1) @Idx = i.name
				FROM	sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
				JOIN	sys.indexes AS i ON i.object_id = os.object_id AND i.index_id = os.index_id
				WHERE	OBJECTPROPERTY(os.object_id, ''IsUserTable'') = 1
				AND		i.name IS NOT NULL
				ORDER BY os.row_lock_wait_in_ms + os.page_latch_wait_in_ms DESC,
						 os.range_scan_count + os.singleton_lookup_count DESC;';
				EXEC @ExecInDB @Sql, N'@Idx SYSNAME OUTPUT', @Idx = @IndexName OUTPUT;
			END

			PRINT N'  대상 인덱스 = ' + ISNULL(@IndexName, N'(없음)');

			;WITH XMLNAMESPACES (DEFAULT 'http://schemas.microsoft.com/sqlserver/2004/07/showplan')
			SELECT TOP (30)
					[section]		= N'D5',
					proc_name		= ISNULL(OBJECT_NAME(st.objectid, st.dbid), N'(adhoc)'),
					qs.execution_count,
					avg_elapsed_ms	= CAST(qs.total_elapsed_time / 1000.0 / NULLIF(qs.execution_count, 0) AS DECIMAL(18,3)),
					avg_logical_rd	= qs.total_logical_reads / NULLIF(qs.execution_count, 0),
					used_as			= n.value('(@PhysicalOp)[1]', 'nvarchar(100)'),
					stmt			= SUBSTRING(st.text, qs.statement_start_offset / 2 + 1,
										  (CASE WHEN qs.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE qs.statement_end_offset END - qs.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_query_stats AS qs
			CROSS APPLY sys.dm_exec_sql_text(qs.sql_handle) AS st
			CROSS APPLY sys.dm_exec_query_plan(qs.plan_handle) AS qp
			CROSS APPLY qp.query_plan.nodes('//RelOp') AS r(n)
			WHERE	st.dbid = @DbId
			AND		n.value('(./IndexScan/Object/@Index)[1]', 'nvarchar(200)') = QUOTENAME(@IndexName)
			ORDER BY qs.execution_count DESC;
		END

		/*==========================================================================================
		  [D6] 인덱스 변경 영향도 - 어떤 모듈이 이 테이블을 참조하는지 (정적 의존성)
		       읽기/쓰기 구분은 정의문에서 근사한다 (dm_sql_referenced_entities 는 해석 실패 시 오류를 던져 쓰지 않는다).
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D6') = 1
		BEGIN
			PRINT N'=== [D6] DRILL: 테이블 참조 모듈 목록 ===';
			SET @Sql = N'
			IF @Tbl IS NULL
				SELECT TOP (1) @Tbl = QUOTENAME(OBJECT_SCHEMA_NAME(os.object_id)) + N''.'' + QUOTENAME(OBJECT_NAME(os.object_id))
				FROM	sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
				WHERE	OBJECTPROPERTY(os.object_id, ''IsUserTable'') = 1
				GROUP BY os.object_id
				ORDER BY SUM(os.leaf_insert_count + os.leaf_delete_count + os.leaf_update_count
							 + os.range_scan_count  + os.singleton_lookup_count) DESC;

			IF @Tbl IS NULL OR OBJECT_ID(@Tbl, N''U'') IS NULL
			BEGIN
				PRINT N''  대상 테이블 = (없음) '' + ISNULL(@Tbl, N'''');
				RETURN;
			END

			PRINT N''  대상 테이블 = '' + @Tbl;

			SELECT	[section]			= N''D6'',
					referencing_obj		= re.referencing_entity_name,
					schema_name			= re.referencing_schema_name,
					obj_type			= o.type_desc,
					writes_table		= CASE WHEN m.definition LIKE N''%INSERT%'' + PARSENAME(@Tbl, 1) + N''%''
											 OR m.definition LIKE N''%UPDATE%'' + PARSENAME(@Tbl, 1) + N''%''
											 OR m.definition LIKE N''%DELETE%'' + PARSENAME(@Tbl, 1) + N''%''
										   THEN 1 ELSE 0 END,
					uses_index_hint		= CASE WHEN m.definition LIKE N''%INDEX(%'' THEN 1 ELSE 0 END,
					exec_count			= ps.execution_count,
					avg_elapsed_ms		= CAST(ps.total_elapsed_time / 1000.0 / NULLIF(ps.execution_count, 0) AS DECIMAL(18,3)),
					total_elapsed_sec	= CAST(ps.total_elapsed_time / 1000000.0 AS DECIMAL(18,2))
			FROM	sys.dm_sql_referencing_entities(@Tbl, N''OBJECT'') AS re
			JOIN	sys.objects AS o ON o.object_id = re.referencing_id
			LEFT JOIN sys.sql_modules AS m ON m.object_id = re.referencing_id
			LEFT JOIN sys.dm_exec_procedure_stats AS ps
				   ON ps.object_id = re.referencing_id AND ps.database_id = DB_ID()
			ORDER BY ps.total_elapsed_time DESC, re.referencing_entity_name;';
			EXEC @ExecInDB @Sql, N'@Tbl NVARCHAR(300)', @Tbl = @Table;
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
EXEC dbo.uspPerfIndex N'AdventureWorks2017'
EXEC dbo.uspPerfIndex N'AdventureWorks2017', N'B', @MinActivity = 0
EXEC dbo.uspPerfIndex N'AdventureWorks2017', N'DRILL'
EXEC dbo.uspPerfIndex N'AdventureWorks2017', N'D6', @Table = N'Sales.SalesOrderHeader'
*/
