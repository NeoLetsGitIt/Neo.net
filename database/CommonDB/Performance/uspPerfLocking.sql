-- [Performance] 06 잠금 / 블로킹 / 데드락
--   OLTP 에서 실제로 장애를 만드는 1순위. 원인은 거의 항상 (1) 트랜잭션을 오래 쥠 [D5] (2) 잠금 순서가 다름 [D6]
--   [수집]  A~E   : 잠금 분포 / 블로킹 체인 / 누적 잠금 대기 / 인덱스별 잠금 / 데드락 카운터
--   [DRILL] D1~D6 : 루트 블로커 상세 / KEY 잠금 → 실제 행 / 최근 데드락 / 잠금 확대 / 장기 트랜잭션 / 세션별 잠금
--   피크 구간에서 2~3초 간격으로 반복 실행할 것.
--   ※ [D2] 는 대상 테이블을 %%lockres%% 로 스캔한다. 행이 수백만 이상이면 주의.
CREATE PROCEDURE [dbo].[uspPerfLocking]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB)
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
	@BlockerSpid	INT				= NULL,		-- [D1] 루트 블로커 SPID. NULL = 가장 오래 막고 있는 세션 자동
	@TargetTable	NVARCHAR(300)	= NULL,		-- [D2] 대상 테이블 (예: N'[dbo].[Orders]'). NULL = KEY 잠금 대기 최다 테이블
	@LongTranSec	INT				= 5			-- [D5] 이 초 이상 열린 트랜잭션만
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
		PRINT N'===== [06] 잠금/블로킹 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 대상 DB 의 잠금 분포 - request_status = 'WAIT' 행이 곧 지금의 경합 지점이다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 현재 잠금 분포 ===';
			SET @Sql = N'
			SELECT	[section]		= N''A'',
					object_name		= ISNULL(OBJECT_NAME(p.object_id), N''(non-table)''),
					index_name		= ISNULL(i.name, N''-''),
					l.resource_type,
					l.request_mode,
					l.request_status,
					lock_cnt		= COUNT(*),
					sessions		= COUNT(DISTINCT l.request_session_id)
			FROM	sys.dm_tran_locks AS l
			LEFT JOIN sys.partitions AS p
				   ON p.hobt_id = l.resource_associated_entity_id
				  AND l.resource_type IN (N''KEY'', N''PAGE'', N''HOBT'', N''RID'')
			LEFT JOIN sys.indexes AS i ON i.object_id = p.object_id AND i.index_id = p.index_id
			WHERE	l.resource_database_id = DB_ID()
			AND		l.request_session_id <> @@SPID
			GROUP BY p.object_id, i.name, l.resource_type, l.request_mode, l.request_status
			ORDER BY CASE l.request_status WHEN N''WAIT'' THEN 0 ELSE 1 END, COUNT(*) DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [B] 블로킹 체인 - lvl = 0 이 루트(아무도 막지 않는데 남을 막는 세션). 조치 대상은 항상 루트다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] 블로킹 체인 ===';
			;WITH req AS (
				SELECT	r.session_id, r.blocking_session_id, r.wait_type, r.wait_time,
						proc_name	= OBJECT_NAME(st.objectid, st.dbid),
						stmt		= CAST(SUBSTRING(st.text, r.statement_start_offset / 2 + 1,
										  (CASE WHEN r.statement_end_offset = -1 THEN DATALENGTH(st.text)
												ELSE r.statement_end_offset END - r.statement_start_offset) / 2 + 1) AS NVARCHAR(MAX))
				FROM	sys.dm_exec_requests AS r
				OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
				WHERE	r.session_id > 50
			),
			roots AS (
				-- 실행 중이면서 남을 막는 루트
				SELECT	lvl = 0, root_spid = q.session_id, q.session_id, q.blocking_session_id,
						wait_type = CAST(q.wait_type AS NVARCHAR(60)), q.wait_time, q.proc_name, q.stmt
				FROM	req AS q
				WHERE	ISNULL(q.blocking_session_id, 0) = 0
				AND		EXISTS (SELECT 1 FROM req AS b WHERE b.blocking_session_id = q.session_id)
				UNION ALL
				-- 실행 중인 요청이 없는(sleeping) 세션이 트랜잭션을 쥔 채 막고 있는 경우
				SELECT	0, s.session_id, s.session_id, CAST(0 AS SMALLINT),
						CAST(N'(sleeping - 열린 트랜잭션)' AS NVARCHAR(60)), CAST(0 AS INT),
						CAST(NULL AS NVARCHAR(128)), CAST(NULL AS NVARCHAR(MAX))
				FROM	sys.dm_exec_sessions AS s
				WHERE	NOT EXISTS (SELECT 1 FROM req AS q WHERE q.session_id = s.session_id)
				AND		EXISTS (SELECT 1 FROM req AS b WHERE b.blocking_session_id = s.session_id)
				UNION ALL
				SELECT	c.lvl + 1, c.root_spid, q.session_id, q.blocking_session_id,
						CAST(q.wait_type AS NVARCHAR(60)), q.wait_time, q.proc_name, q.stmt
				FROM	req AS q
				JOIN	roots AS c ON q.blocking_session_id = c.session_id
				WHERE	q.session_id <> c.session_id
			)
			SELECT	[section]	= N'B',
					chain.root_spid,
					chain.lvl,
					tree		= REPLICATE(N'    ', chain.lvl) + CAST(chain.session_id AS NVARCHAR(10)),
					blocked_by	= chain.blocking_session_id,
					chain.wait_type,
					wait_ms		= chain.wait_time,
					chain.proc_name,
					host		= s.host_name,
					program		= s.program_name,
					login		= s.login_name,
					tran_begin	= tat.transaction_begin_time,
					tran_sec	= DATEDIFF(SECOND, tat.transaction_begin_time, GETDATE()),
					chain.stmt
			FROM	roots AS chain
			LEFT JOIN sys.dm_exec_sessions AS s ON s.session_id = chain.session_id
			LEFT JOIN sys.dm_tran_session_transactions AS tst ON tst.session_id = chain.session_id
			LEFT JOIN sys.dm_tran_active_transactions AS tat ON tat.transaction_id = tst.transaction_id
			ORDER BY chain.root_spid, chain.lvl, chain.session_id
			OPTION (MAXRECURSION 100);
		END

		/*==========================================================================================
		  [C] 누적 잠금 대기 - 어떤 잠금 모드에서 시간을 잃고 있는가
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] 누적 잠금 대기 (LCK_M_*) ===';
			SELECT	[section]	= N'C',
					ws.wait_type,
					lock_mode	= REPLACE(ws.wait_type, N'LCK_M_', N''),
					ws.waiting_tasks_count,
					wait_sec	= CAST(ws.wait_time_ms / 1000.0 AS DECIMAL(18,1)),
					avg_wait_ms	= CAST(1.0 * ws.wait_time_ms / NULLIF(ws.waiting_tasks_count, 0) AS DECIMAL(18,2)),
					max_wait_ms	= ws.max_wait_time_ms,
					pct			= CAST(100.0 * ws.wait_time_ms / NULLIF(SUM(ws.wait_time_ms) OVER (), 0) AS DECIMAL(5,2))
			FROM	sys.dm_os_wait_stats AS ws
			WHERE	ws.wait_type LIKE N'LCK[_]M[_]%'
			AND		ws.waiting_tasks_count > 0
			ORDER BY ws.wait_time_ms DESC;
		END

		/*==========================================================================================
		  [D] 인덱스별 잠금 대기 / 잠금 확대 (누적) - escalation_attempt 가 0 이 아니면 [D4] 참조
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] 인덱스별 잠금 통계 (상위 25) ===';
			SET @Sql = N'
			SELECT TOP (25)
					[section]			= N''D'',
					table_name			= OBJECT_NAME(os.object_id),
					index_name			= ISNULL(i.name, N''(heap)''),
					i.type_desc,
					row_lock_waits		= os.row_lock_wait_count,
					row_lock_wait_ms	= os.row_lock_wait_in_ms,
					avg_row_lock_ms		= CAST(1.0 * os.row_lock_wait_in_ms / NULLIF(os.row_lock_wait_count, 0) AS DECIMAL(12,2)),
					page_lock_waits		= os.page_lock_wait_count,
					page_lock_wait_ms	= os.page_lock_wait_in_ms,
					avg_page_lock_ms	= CAST(1.0 * os.page_lock_wait_in_ms / NULLIF(os.page_lock_wait_count, 0) AS DECIMAL(12,2)),
					escalation_attempt	= os.index_lock_promotion_attempt_count,
					escalation_done		= os.index_lock_promotion_count,
					page_latch_wait_ms	= os.page_latch_wait_in_ms,
					range_scans			= os.range_scan_count,
					singleton_lookups	= os.singleton_lookup_count
			FROM	sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
			JOIN	sys.indexes AS i ON i.object_id = os.object_id AND i.index_id = os.index_id
			WHERE	OBJECTPROPERTY(os.object_id, ''IsUserTable'') = 1
			AND		(os.row_lock_wait_in_ms > 0 OR os.page_lock_wait_in_ms > 0 OR os.index_lock_promotion_attempt_count > 0)
			ORDER BY os.row_lock_wait_in_ms + os.page_lock_wait_in_ms DESC;';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [E] 데드락 / 잠금 카운터 (인스턴스 누적)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] 데드락 카운터 ===';
			SELECT	[section]		= N'E',
					counter_name	= RTRIM(counter_name),
					instance		= RTRIM(instance_name),
					cntr_value
			FROM	sys.dm_os_performance_counters
			WHERE	counter_name IN (N'Number of Deadlocks/sec', N'Lock Waits/sec', N'Lock Wait Time (ms)',
									 N'Lock Timeouts/sec', N'Average Wait Time (ms)')
			AND		RTRIM(instance_name) IN (N'_Total', N'Key', N'Page', N'Object', N'RID');
		END

		/*==========================================================================================
		  [D1] 루트 블로커 전체 프로파일 - 세션 / 마지막 문장 / 트랜잭션 / 보유 잠금
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			PRINT N'=== [D1] DRILL: 루트 블로커 상세 ===';

			-- 자동 선정: 남을 막는데 자신은 막히지 않은 세션 중 가장 오래 기다리게 만든 세션
			IF ISNULL(@BlockerSpid, 0) = 0
				SELECT TOP (1) @BlockerSpid = r.blocking_session_id
				FROM	sys.dm_exec_requests AS r
				WHERE	r.blocking_session_id > 0
				AND		NOT EXISTS (SELECT 1 FROM sys.dm_exec_requests AS r2
									WHERE r2.session_id = r.blocking_session_id AND r2.blocking_session_id > 0)
				ORDER BY r.wait_time DESC;

			IF ISNULL(@BlockerSpid, 0) > 0
			BEGIN
				PRINT N'  대상 SPID = ' + CAST(@BlockerSpid AS NVARCHAR(10));

				SELECT	[section]	= N'D1-1',
						s.session_id, s.login_name, s.host_name, s.program_name,
						s.status, s.cpu_time, s.memory_usage, s.total_elapsed_time,
						s.reads, s.writes, s.logical_reads,
						s.last_request_start_time, s.last_request_end_time,
						s.transaction_isolation_level,
						iso			= CASE s.transaction_isolation_level
										  WHEN 0 THEN N'Unspecified' WHEN 1 THEN N'ReadUncommitted'
										  WHEN 2 THEN N'ReadCommitted' WHEN 3 THEN N'Repeatable'
										  WHEN 4 THEN N'Serializable' WHEN 5 THEN N'Snapshot' END,
						open_trans	= s.open_transaction_count,
						last_sql	= bt.text
				FROM	sys.dm_exec_sessions AS s
				LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = s.session_id
				OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
				WHERE	s.session_id = @BlockerSpid;

				PRINT N'--- 활성 트랜잭션 ---';
				SELECT	[section]	= N'D1-2',
						tat.transaction_id, tat.name, tat.transaction_begin_time,
						elapsed_sec	= DATEDIFF(SECOND, tat.transaction_begin_time, GETDATE()),
						tran_type	= CASE tat.transaction_type
										  WHEN 1 THEN N'읽기/쓰기' WHEN 2 THEN N'읽기전용'
										  WHEN 3 THEN N'시스템' WHEN 4 THEN N'분산' END,
						tran_state	= CASE tat.transaction_state
										  WHEN 0 THEN N'초기화중' WHEN 1 THEN N'미초기화' WHEN 2 THEN N'활성'
										  WHEN 3 THEN N'종료(읽기전용)' WHEN 4 THEN N'커밋시작(분산)'
										  WHEN 5 THEN N'확인대기' WHEN 6 THEN N'커밋됨' WHEN 7 THEN N'롤백중'
										  WHEN 8 THEN N'롤백됨' END,
						log_used_kb	= tdt.database_transaction_log_bytes_used / 1024,
						log_rows	= tdt.database_transaction_log_record_count
				FROM	sys.dm_tran_session_transactions AS tst
				JOIN	sys.dm_tran_active_transactions AS tat ON tat.transaction_id = tst.transaction_id
				LEFT JOIN sys.dm_tran_database_transactions AS tdt
					   ON tdt.transaction_id = tst.transaction_id AND tdt.database_id = @DbId
				WHERE	tst.session_id = @BlockerSpid;

				PRINT N'--- 이 세션이 대상 DB 에서 보유한 잠금 ---';
				SET @Sql = N'
				SELECT	[section]	= N''D1-3'',
						object_name	= ISNULL(OBJECT_NAME(p.object_id), N''(non-table)''),
						index_name	= ISNULL(i.name, N''-''),
						l.resource_type, l.request_mode, l.request_status,
						lock_cnt	= COUNT(*)
				FROM	sys.dm_tran_locks AS l
				LEFT JOIN sys.partitions AS p
					   ON p.hobt_id = l.resource_associated_entity_id
					  AND l.resource_type IN (N''KEY'', N''PAGE'', N''HOBT'', N''RID'')
				LEFT JOIN sys.indexes AS i ON i.object_id = p.object_id AND i.index_id = p.index_id
				WHERE	l.request_session_id = @Spid
				AND		l.resource_database_id = DB_ID()
				GROUP BY p.object_id, i.name, l.resource_type, l.request_mode, l.request_status
				ORDER BY COUNT(*) DESC;';
				EXEC @ExecInDB @Sql, N'@Spid INT', @Spid = @BlockerSpid;
			END
			ELSE
				PRINT N'  (현재 블로킹 없음)';
		END

		/*==========================================================================================
		  [D2] 대기 중인 KEY 잠금 → 실제 행 특정 (%%lockres%% 로 대상 테이블을 직접 참조)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 대기 중 KEY 잠금 → 실제 행 ===';

			IF @TargetTable IS NULL
			BEGIN
				SET @Sql = N'
				SELECT TOP (1)
						@Tbl = QUOTENAME(OBJECT_SCHEMA_NAME(p.object_id)) + N''.'' + QUOTENAME(OBJECT_NAME(p.object_id))
				FROM	sys.dm_tran_locks AS l
				JOIN	sys.partitions AS p ON p.hobt_id = l.resource_associated_entity_id
				WHERE	l.request_status = N''WAIT''
				AND		l.resource_type = N''KEY''
				AND		l.resource_database_id = DB_ID()
				AND		OBJECTPROPERTY(p.object_id, ''IsUserTable'') = 1
				GROUP BY p.object_id
				ORDER BY COUNT(*) DESC;';
				EXEC @ExecInDB @Sql, N'@Tbl NVARCHAR(300) OUTPUT', @Tbl = @TargetTable OUTPUT;
			END

			IF @TargetTable IS NULL
				PRINT N'  (지금 KEY 잠금 대기가 없다 - 경합 중일 때 다시 실행할 것)';
			ELSE
			BEGIN
				-- 대상 DB 에서 존재하는 사용자 테이블인지 확인하고, 이름을 정규화한다 (동적 SQL 주입 방지)
				DECLARE @TableObjectId INT;
				SET @Sql = N'SELECT @Id = OBJECT_ID(@Tbl, N''U'');';
				EXEC @ExecInDB @Sql, N'@Tbl NVARCHAR(300), @Id INT OUTPUT', @Tbl = @TargetTable, @Id = @TableObjectId OUTPUT;

				IF @TableObjectId IS NULL
					PRINT N'  (대상 DB 에 테이블이 없음: ' + @TargetTable + N')';
				ELSE
				BEGIN
					SET @TargetTable = QUOTENAME(OBJECT_SCHEMA_NAME(@TableObjectId, @DbId)) + N'.' + QUOTENAME(OBJECT_NAME(@TableObjectId, @DbId));
					PRINT N'  대상 테이블 = ' + @TargetTable;

					SET @Sql = N'
					;WITH waiting AS (
						SELECT	l.request_session_id,
								l.resource_description,
								l.request_mode,
								index_name = i.name
						FROM	sys.dm_tran_locks AS l
						JOIN	sys.partitions AS p ON p.hobt_id = l.resource_associated_entity_id
						JOIN	sys.indexes AS i ON i.object_id = p.object_id AND i.index_id = p.index_id
						WHERE	l.request_status = N''WAIT''
						AND		l.resource_type = N''KEY''
						AND		l.resource_database_id = DB_ID()
						AND		p.object_id = @Id
					)
					SELECT	[section] = N''D2'', w.request_session_id, w.request_mode, w.index_name, w.resource_description, t.*
					FROM	waiting AS w
					LEFT JOIN ' + @TargetTable + N' AS t WITH (NOLOCK)
						   ON %%lockres%% = w.resource_description
					ORDER BY w.request_session_id;';
					EXEC @ExecInDB @Sql, N'@Id INT', @Id = @TableObjectId;
				END
			END
		END

		/*==========================================================================================
		  [D3] 최근 데드락 요약 (system_health 링버퍼)
		       deadlock_graph 열의 XML 을 .xdl 로 저장하면 SSMS 에서 그래프로 볼 수 있다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: 최근 데드락 요약 (system_health) ===';
			;WITH xe AS (
				SELECT	target_xml = CONVERT(XML, xet.target_data)
				FROM	sys.dm_xe_session_targets AS xet
				JOIN	sys.dm_xe_sessions AS xes ON xes.address = xet.event_session_address
				WHERE	xes.name = N'system_health'
				AND		xet.target_name = N'ring_buffer'
			),
			dl AS (
				SELECT	event_time	= ev.value('(@timestamp)[1]', 'datetime2'),
						graph		= ev.query('(data/value/deadlock)[1]')
				FROM	xe
				CROSS APPLY xe.target_xml.nodes('//RingBufferTarget/event[@name="xml_deadlock_report"]') AS t(ev)
			)
			SELECT TOP (30)
					[section]			= N'D3',
					event_time_local	= DATEADD(MINUTE, DATEDIFF(MINUTE, GETUTCDATE(), GETDATE()), dl.event_time),
					victim_proc			= dl.graph.value('(deadlock/victim-list/victimProcess/@id)[1]', 'nvarchar(50)'),
					proc_count			= dl.graph.value('count(deadlock/process-list/process)', 'int'),
					involved_procs		= STUFF((SELECT DISTINCT N', ' + p.value('(@procname)[1]', 'nvarchar(200)')
												 FROM dl.graph.nodes('deadlock/process-list/process') AS n(p)
												 FOR XML PATH('')), 1, 2, N''),
					involved_objects	= STUFF((SELECT DISTINCT N', ' + r.value('(@objectname)[1]', 'nvarchar(200)')
														+ N'.' + ISNULL(r.value('(@indexname)[1]', 'nvarchar(200)'), N'(heap)')
												 FROM dl.graph.nodes('deadlock/resource-list/*') AS m(r)
												 FOR XML PATH('')), 1, 2, N''),
					lock_modes			= STUFF((SELECT DISTINCT N', ' + r.value('(@mode)[1]', 'nvarchar(20)')
												 FROM dl.graph.nodes('deadlock/resource-list/*/owner-list/owner') AS m(r)
												 FOR XML PATH('')), 1, 2, N''),
					deadlock_graph		= dl.graph
			FROM	dl
			ORDER BY dl.event_time DESC;
		END

		/*==========================================================================================
		  [D4] 잠금 확대(Lock Escalation) 설정 및 발생
		       확대 시도가 있었던 테이블 + 기본값(TABLE)이 아닌 테이블 + 100만 행 이상 테이블
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 잠금 확대 설정 및 발생 ===';
			SET @Sql = N'
			;WITH rc AS (
				SELECT	p.object_id, row_count = SUM(p.rows)
				FROM	sys.partitions AS p
				WHERE	p.index_id IN (0, 1)
				GROUP BY p.object_id
			)
			SELECT	[section]			= N''D4'',
					table_name			= OBJECT_NAME(t.object_id),
					t.lock_escalation_desc,
					escalation_attempt	= ISNULL(SUM(os.index_lock_promotion_attempt_count), 0),
					escalation_count	= ISNULL(SUM(os.index_lock_promotion_count), 0),
					row_count			= MAX(rc.row_count),
					verdict				= CASE WHEN ISNULL(SUM(os.index_lock_promotion_count), 0) > 0
											   THEN N''!! 잠금 확대 발생 - 테이블 단위 차단 위험''
											   ELSE N''OK'' END
			FROM	sys.tables AS t
			LEFT JOIN rc ON rc.object_id = t.object_id
			LEFT JOIN sys.dm_db_index_operational_stats(DB_ID(), NULL, NULL, NULL) AS os
				   ON os.object_id = t.object_id
			GROUP BY t.object_id, t.lock_escalation_desc
			HAVING	ISNULL(SUM(os.index_lock_promotion_attempt_count), 0) > 0
			OR		t.lock_escalation_desc <> N''TABLE''			-- 기본값이 아닌 = 누군가 의도적으로 바꾼 테이블
			OR		MAX(rc.row_count) > 1000000
			ORDER BY ISNULL(SUM(os.index_lock_promotion_count), 0) DESC,
					 ISNULL(SUM(os.index_lock_promotion_attempt_count), 0) DESC,
					 OBJECT_NAME(t.object_id);';
			EXEC @ExecInDB @Sql;
		END

		/*==========================================================================================
		  [D5] 장기 트랜잭션 - 블로킹의 근본 원인 대부분이 여기 있다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: 장기 트랜잭션 (' + CAST(@LongTranSec AS NVARCHAR(10)) + N'초 이상) ===';
			SELECT	[section]		= N'D5',
					s.session_id,
					tran_sec		= DATEDIFF(SECOND, tat.transaction_begin_time, GETDATE()),
					tat.transaction_begin_time,
					tran_state		= CASE tat.transaction_state
										  WHEN 2 THEN N'활성' WHEN 3 THEN N'종료(읽기전용)' WHEN 7 THEN N'롤백중'
										  WHEN 8 THEN N'롤백됨' ELSE CAST(tat.transaction_state AS NVARCHAR(10)) END,
					log_used_kb		= tdt.database_transaction_log_bytes_used / 1024,
					log_records		= tdt.database_transaction_log_record_count,
					session_status	= s.status,
					request_status	= r.status,
					r.wait_type, r.blocking_session_id,
					host			= s.host_name,
					program			= s.program_name,
					login			= s.login_name,
					current_proc	= OBJECT_NAME(st.objectid, st.dbid),
					last_sql		= SUBSTRING(ISNULL(st.text, bt.text), 1, 600)
			FROM	sys.dm_tran_active_transactions AS tat
			JOIN	sys.dm_tran_session_transactions AS tst ON tst.transaction_id = tat.transaction_id
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = tst.session_id
			LEFT JOIN sys.dm_tran_database_transactions AS tdt
				   ON tdt.transaction_id = tat.transaction_id AND tdt.database_id = @DbId
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = s.session_id
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = s.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
			WHERE	DATEDIFF(SECOND, tat.transaction_begin_time, GETDATE()) >= @LongTranSec
			AND		s.is_user_process = 1
			AND		s.session_id <> @@SPID
			ORDER BY tat.transaction_begin_time;
		END

		/*==========================================================================================
		  [D6] 세션별 보유 잠금 - 데드락 예방 점검
		       같은 두 테이블(A, B)을 쥔 세션이 둘 이상이고 한쪽은 A→B, 다른 쪽은 B→A 면 데드락 후보다.
		       잠금 획득 "시각" 은 DMV 에 없다. 순서는 SP 코드나 데드락 그래프([D3])로 확인한다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D6') = 1
		BEGIN
			PRINT N'=== [D6] DRILL: 세션별 보유 잠금 (여러 테이블을 쥔 세션 우선) ===';
			SET @Sql = N'
			SELECT	[section]		= N''D6'',
					l.request_session_id,
					table_name		= OBJECT_NAME(p.object_id),
					locked_units	= COUNT(*) OVER (PARTITION BY l.request_session_id),	-- 이 세션이 쥔 (객체,인덱스) 조합 수
					index_name		= ISNULL(i.name, N''-''),
					l.resource_type,
					modes			= STUFF((SELECT DISTINCT N'','' + l2.request_mode
											 FROM sys.dm_tran_locks AS l2
											 WHERE l2.request_session_id = l.request_session_id
											 AND   l2.resource_associated_entity_id = l.resource_associated_entity_id
											 FOR XML PATH('''')), 1, 1, N''''),
					lock_cnt		= COUNT(*),
					waiting			= SUM(CASE WHEN l.request_status = N''WAIT'' THEN 1 ELSE 0 END),
					current_proc	= MAX(OBJECT_NAME(st.objectid, st.dbid))
			FROM	sys.dm_tran_locks AS l
			JOIN	sys.partitions AS p ON p.hobt_id = l.resource_associated_entity_id
			LEFT JOIN sys.indexes AS i ON i.object_id = p.object_id AND i.index_id = p.index_id
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = l.request_session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	l.resource_database_id = DB_ID()
			AND		l.request_session_id > 50
			AND		l.request_session_id <> @@SPID
			AND		l.resource_type IN (N''KEY'', N''PAGE'', N''HOBT'', N''RID'')
			GROUP BY l.request_session_id, p.object_id, i.name, l.resource_type, l.resource_associated_entity_id
			ORDER BY COUNT(*) OVER (PARTITION BY l.request_session_id) DESC,		-- 여러 객체를 쥔 세션부터
					 l.request_session_id,
					 OBJECT_NAME(p.object_id);';
			EXEC @ExecInDB @Sql;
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
EXEC dbo.uspPerfLocking N'AdventureWorks2017'
EXEC dbo.uspPerfLocking N'AdventureWorks2017', N'DRILL'
EXEC dbo.uspPerfLocking N'AdventureWorks2017', N'D2', @TargetTable = N'[Sales].[SalesOrderHeader]'
*/
