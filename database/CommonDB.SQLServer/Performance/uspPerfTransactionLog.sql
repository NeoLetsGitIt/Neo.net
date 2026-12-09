-- [Performance] 09 트랜잭션 / 트랜잭션 로그
--   (1) 로그 쓰기가 따라오는가 (2) 트랜잭션이 짧게 끝나는가 - 이 둘이 전부다.
--   [수집]  A~F   : 로그 공간·재사용 차단 / VLF / 활성 트랜잭션 / 로그 대기·카운터 / 백업 이력 / 격리 수준 분포
--   [DRILL] D1~D6 : 가장 오래된 트랜잭션 / 로그 소비 상위 / 유휴+열린 트랜잭션 / 롤백 중 / 재사용 차단 원인 / 쓰기 SP 대기 성분
CREATE PROCEDURE [dbo].[uspPerfTransactionLog]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB)
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
	@ProcFilter		NVARCHAR(200)	= NULL		-- [D6] SP 이름 패턴. NULL = 전체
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

	BEGIN TRY
		PRINT N'===== [09] 트랜잭션/로그 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 로그 공간 사용률 + 재사용 차단 사유 (전체 DB)
		      LOG_BACKUP → 로그 백업 주기 부족 / ACTIVE_TRANSACTION → 방치된 트랜잭션 ([D1]/[D3])
		      REPLICATION / CDC → 배포·캡처 지연 / AVAILABILITY_REPLICA → 보조 복제본 지연
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 로그 공간 사용률 ===';
			SELECT	[section]		= N'A',
					db_name			= d.name,
					log_size_mb		= CAST(ls.total_log_size_mb AS DECIMAL(12,2)),
					log_used_mb		= CAST(ls.active_log_size_mb AS DECIMAL(12,2)),
					used_pct		= CAST(100.0 * ls.active_log_size_mb / NULLIF(ls.total_log_size_mb, 0) AS DECIMAL(5,2)),
					since_backup_mb	= CAST(ls.log_since_last_log_backup_mb AS DECIMAL(12,2)),
					vlf_count		= ls.total_vlf_count,
					d.log_reuse_wait_desc,
					d.recovery_model_desc,
					verdict			= CASE WHEN 100.0 * ls.active_log_size_mb / NULLIF(ls.total_log_size_mb, 0) > 80 THEN N'!! 로그 사용률 80% 초과'
										   WHEN d.log_reuse_wait_desc NOT IN (N'NOTHING', N'CHECKPOINT') THEN N'!! 로그 재사용 차단: ' + d.log_reuse_wait_desc
										   ELSE N'OK' END
			FROM	sys.databases AS d
			CROSS APPLY sys.dm_db_log_stats(d.database_id) AS ls
			WHERE	d.state = 0
			ORDER BY IIF(d.database_id = @DbId, 0, 1), d.name;
		END

		/*==========================================================================================
		  [B] VLF (가상 로그 파일) 개수 - 수천 개면 작은 단위 자동증가가 반복된 것 (uspPerfInstanceConfig [D3])
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] VLF 개수 / 활성 구간 ===';
			SELECT	[section]		= N'B',
					db_name			= @DatabaseName,
					vlf_count		= COUNT(*),
					active_vlf		= SUM(CASE WHEN li.vlf_active = 1 THEN 1 ELSE 0 END),
					vlf_total_mb	= CAST(SUM(li.vlf_size_mb) AS DECIMAL(12,1)),
					min_vlf_mb		= CAST(MIN(li.vlf_size_mb) AS DECIMAL(12,2)),
					max_vlf_mb		= CAST(MAX(li.vlf_size_mb) AS DECIMAL(12,2)),
					verdict			= CASE WHEN COUNT(*) > 1000 THEN N'!! VLF 과다 - 로그 재구성 검토'
										   WHEN COUNT(*) > 500  THEN N'주의'
										   ELSE N'OK' END
			FROM	sys.dm_db_log_info(@DbId) AS li;
		END

		/*==========================================================================================
		  [C] 현재 활성 트랜잭션 - 열린 시간 순 (log_* 는 대상 DB 기준)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] 활성 트랜잭션 ===';
			SELECT	[section]		= N'C',
					s.session_id,
					tran_sec		= DATEDIFF(SECOND, tat.transaction_begin_time, GETDATE()),
					tat.transaction_begin_time,
					tat.name,
					tran_type		= CASE tat.transaction_type
										  WHEN 1 THEN N'읽기/쓰기' WHEN 2 THEN N'읽기전용'
										  WHEN 3 THEN N'시스템'    WHEN 4 THEN N'분산' END,
					tran_state		= CASE tat.transaction_state
										  WHEN 0 THEN N'초기화중'   WHEN 1 THEN N'미초기화'  WHEN 2 THEN N'활성'
										  WHEN 3 THEN N'종료(읽기전용)' WHEN 4 THEN N'커밋시작(분산)'
										  WHEN 5 THEN N'확인대기'   WHEN 6 THEN N'커밋됨'
										  WHEN 7 THEN N'롤백중'     WHEN 8 THEN N'롤백됨' END,
					log_used_kb		= tdt.database_transaction_log_bytes_used / 1024,
					log_reserved_kb	= tdt.database_transaction_log_bytes_reserved / 1024,
					log_records		= tdt.database_transaction_log_record_count,
					session_status	= s.status,
					request_status	= r.status,
					r.command, r.wait_type, r.blocking_session_id,
					host			= s.host_name,
					program			= s.program_name,
					proc_name		= OBJECT_NAME(st.objectid, st.dbid),
					last_sql		= SUBSTRING(ISNULL(st.text, bt.text), 1, 500)
			FROM	sys.dm_tran_active_transactions AS tat
			JOIN	sys.dm_tran_session_transactions AS tst ON tst.transaction_id = tat.transaction_id
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = tst.session_id
			LEFT JOIN sys.dm_tran_database_transactions AS tdt
				   ON tdt.transaction_id = tat.transaction_id AND tdt.database_id = @DbId
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = s.session_id
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = s.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
			WHERE	s.is_user_process = 1
			AND		s.session_id <> @@SPID
			ORDER BY tat.transaction_begin_time;
		END

		/*==========================================================================================
		  [D] 로그 관련 대기 / 카운터 - WRITELOG: 로그 디스크 지연 / LOGBUFFER: 커밋 폭주
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D-1] 로그 관련 대기 ===';
			SELECT	[section]	= N'D-1',
					ws.wait_type, ws.waiting_tasks_count,
					wait_sec	= CAST(ws.wait_time_ms / 1000.0 AS DECIMAL(18,1)),
					avg_wait_ms	= CAST(1.0 * ws.wait_time_ms / NULLIF(ws.waiting_tasks_count, 0) AS DECIMAL(18,3)),
					max_wait_ms	= ws.max_wait_time_ms
			FROM	sys.dm_os_wait_stats AS ws
			WHERE	ws.wait_type IN (N'WRITELOG', N'LOGBUFFER', N'LOGMGR_RESERVE_APPEND',
									 N'LOGMGR_FLUSH', N'LOGMGR_PMM_LOG', N'PREEMPTIVE_OS_WRITEFILEGATHER',
									 N'DIRTY_PAGE_TABLE_LOCK')
			ORDER BY ws.wait_time_ms DESC;

			PRINT N'=== [D-2] 로그/트랜잭션 카운터 (누적) ===';
			SELECT	[section]		= N'D-2',
					counter_name	= RTRIM(counter_name),
					instance		= RTRIM(instance_name),
					cntr_value
			FROM	sys.dm_os_performance_counters
			WHERE	counter_name IN (N'Log Flushes/sec', N'Log Flush Wait Time', N'Log Flush Waits/sec',
									 N'Log Bytes Flushed/sec', N'Log Growths', N'Log Shrinks',
									 N'Log Truncations', N'Percent Log Used',
									 N'Transactions/sec', N'Write Transactions/sec',
									 N'Longest Transaction Running Time', N'Active Transactions')
			AND		(RTRIM(instance_name) = @DatabaseName OR RTRIM(instance_name) IN (N'_Total', N''))
			ORDER BY counter_name, instance;
		END

		/*==========================================================================================
		  [E] 최근 백업 이력 - 로그 백업이 밀리면 [A] 의 LOG_BACKUP 대기로 이어진다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] 최근 백업 이력 ===';
			SELECT TOP (20)
					[section]		= N'E',
					db_name			= bs.database_name,
					backup_type		= CASE bs.type WHEN 'D' THEN N'FULL' WHEN 'I' THEN N'DIFF'
												   WHEN 'L' THEN N'LOG'  ELSE bs.type END,
					bs.backup_start_date,
					bs.backup_finish_date,
					duration_sec	= DATEDIFF(SECOND, bs.backup_start_date, bs.backup_finish_date),
					size_mb			= CAST(bs.backup_size / 1048576.0 AS DECIMAL(12,2)),
					compressed_mb	= CAST(bs.compressed_backup_size / 1048576.0 AS DECIMAL(12,2)),
					minutes_ago		= DATEDIFF(MINUTE, bs.backup_finish_date, GETDATE())
			FROM	msdb.dbo.backupset AS bs
			WHERE	bs.database_name = @DatabaseName
			ORDER BY bs.backup_finish_date DESC;
		END

		/*==========================================================================================
		  [F] 세션 격리 수준 분포 - SERIALIZABLE 세션이 섞여 있으면 범위 잠금으로 경합이 급증한다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'F') = 1
		BEGIN
			PRINT N'=== [F] 세션 격리 수준 분포 ===';
			SELECT	[section]	= N'F',
					iso			= CASE s.transaction_isolation_level
									  WHEN 0 THEN N'Unspecified'   WHEN 1 THEN N'ReadUncommitted'
									  WHEN 2 THEN N'ReadCommitted' WHEN 3 THEN N'RepeatableRead'
									  WHEN 4 THEN N'Serializable'  WHEN 5 THEN N'Snapshot' END,
					sessions	= COUNT(*),
					with_tran	= SUM(CASE WHEN s.open_transaction_count > 0 THEN 1 ELSE 0 END),
					hosts		= COUNT(DISTINCT s.host_name),
					programs	= STUFF((SELECT DISTINCT N', ' + ISNULL(s2.program_name, N'(null)')
										 FROM sys.dm_exec_sessions AS s2
										 WHERE s2.transaction_isolation_level = s.transaction_isolation_level
										 AND   s2.is_user_process = 1
										 FOR XML PATH('')), 1, 2, N'')
			FROM	sys.dm_exec_sessions AS s
			WHERE	s.is_user_process = 1
			GROUP BY s.transaction_isolation_level
			ORDER BY COUNT(*) DESC;
		END

		/*==========================================================================================
		  [D1] 가장 오래된 활성 트랜잭션 - [A] 가 ACTIVE_TRANSACTION 이면 여기 나오는 세션이 원인이다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			PRINT N'=== [D1] DRILL: 가장 오래된 트랜잭션 ===';
			DBCC OPENTRAN(@DatabaseName) WITH TABLERESULTS, NO_INFOMSGS;

			SELECT TOP (10)
					[section]		= N'D1',
					s.session_id,
					tran_sec		= DATEDIFF(SECOND, tat.transaction_begin_time, GETDATE()),
					tat.transaction_begin_time,
					log_used_mb		= CAST(tdt.database_transaction_log_bytes_used / 1048576.0 AS DECIMAL(12,3)),
					log_records		= tdt.database_transaction_log_record_count,
					begin_lsn		= tdt.database_transaction_begin_lsn,
					s.status, s.host_name, s.program_name, s.login_name,
					open_trans		= s.open_transaction_count,
					last_request	= s.last_request_start_time,
					last_sql		= SUBSTRING(bt.text, 1, 800)
			FROM	sys.dm_tran_active_transactions AS tat
			JOIN	sys.dm_tran_session_transactions AS tst ON tst.transaction_id = tat.transaction_id
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = tst.session_id
			JOIN	sys.dm_tran_database_transactions AS tdt
				  ON tdt.transaction_id = tat.transaction_id AND tdt.database_id = @DbId
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = s.session_id
			OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
			WHERE	s.session_id <> @@SPID
			ORDER BY tat.transaction_begin_time;
		END

		/*==========================================================================================
		  [D2] 로그를 많이 쓰는 트랜잭션 - 대량 DELETE/UPDATE 가 끼어들었는지 (배치 크기를 쪼갤 대상)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 로그 소비 상위 트랜잭션 ===';
			SELECT	[section]		= N'D2',
					s.session_id,
					log_used_mb		= CAST(tdt.database_transaction_log_bytes_used / 1048576.0 AS DECIMAL(12,3)),
					log_reserved_mb	= CAST(tdt.database_transaction_log_bytes_reserved / 1048576.0 AS DECIMAL(12,3)),
					log_records		= tdt.database_transaction_log_record_count,
					tran_sec		= DATEDIFF(SECOND, tat.transaction_begin_time, GETDATE()),
					proc_name		= OBJECT_NAME(st.objectid, st.dbid),
					r.command, r.status,
					rows_affected	= r.row_count,
					host			= s.host_name,
					program			= s.program_name,
					stmt			= SUBSTRING(st.text, ISNULL(r.statement_start_offset, 0) / 2 + 1,
										  (CASE WHEN ISNULL(r.statement_end_offset, -1) = -1 THEN DATALENGTH(st.text)
												ELSE r.statement_end_offset END - ISNULL(r.statement_start_offset, 0)) / 2 + 1)
			FROM	sys.dm_tran_database_transactions AS tdt
			JOIN	sys.dm_tran_session_transactions AS tst ON tst.transaction_id = tdt.transaction_id
			JOIN	sys.dm_tran_active_transactions AS tat ON tat.transaction_id = tdt.transaction_id
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = tst.session_id
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = s.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	tdt.database_id = @DbId
			AND		s.session_id <> @@SPID
			ORDER BY tdt.database_transaction_log_bytes_used DESC;
		END

		/*==========================================================================================
		  [D3] 유휴 상태인데 트랜잭션이 열려 있는 세션 - "BEGIN TRAN 후 커밋을 안 보낸 채 놀고 있음"
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: 유휴 + 열린 트랜잭션 (애플리케이션 결함 의심) ===';
			SELECT	[section]		= N'D3',
					s.session_id, s.status,
					s.open_transaction_count,
					idle_sec		= DATEDIFF(SECOND, s.last_request_end_time, GETDATE()),
					tran_sec		= DATEDIFF(SECOND, tat.transaction_begin_time, GETDATE()),
					s.last_request_start_time, s.last_request_end_time,
					s.host_name, s.program_name, s.login_name,
					c.client_net_address,
					log_used_kb		= tdt.database_transaction_log_bytes_used / 1024,
					blocking_cnt	= (SELECT COUNT(*) FROM sys.dm_exec_requests AS r2 WHERE r2.blocking_session_id = s.session_id),
					last_sql		= SUBSTRING(bt.text, 1, 800)
			FROM	sys.dm_exec_sessions AS s
			JOIN	sys.dm_tran_session_transactions AS tst ON tst.session_id = s.session_id
			JOIN	sys.dm_tran_active_transactions AS tat ON tat.transaction_id = tst.transaction_id
			LEFT JOIN sys.dm_tran_database_transactions AS tdt
				   ON tdt.transaction_id = tat.transaction_id AND tdt.database_id = @DbId
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = s.session_id
			OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
			WHERE	s.status = N'sleeping'
			AND		s.is_user_process = 1
			ORDER BY tat.transaction_begin_time;
		END

		/*==========================================================================================
		  [D4] 롤백 진행 중인 세션 - 롤백은 취소할 수 없다. 남은 시간을 보고 기다릴지 판단한다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 롤백 진행 중 ===';
			SELECT	[section]		= N'D4',
					r.session_id, r.command, r.status,
					pct_complete	= CAST(r.percent_complete AS DECIMAL(5,2)),
					elapsed_sec		= r.total_elapsed_time / 1000,
					est_remain_sec	= r.estimated_completion_time / 1000,
					r.wait_type,
					host			= s.host_name,
					program			= s.program_name,
					last_sql		= SUBSTRING(bt.text, 1, 500)
			FROM	sys.dm_exec_requests AS r
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = r.session_id
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = r.session_id
			OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
			WHERE	r.command IN (N'KILLED/ROLLBACK', N'ROLLBACK TRANSACTION')
			OR		r.status = N'rollback';
		END

		/*==========================================================================================
		  [D5] 로그 재사용 차단 원인별 추가 확인
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: 로그 재사용 차단 원인 ===';
			DECLARE @Reuse NVARCHAR(60) = (SELECT log_reuse_wait_desc FROM sys.databases WHERE database_id = @DbId);

			SELECT	[section]			= N'D5',
					db_name				= d.name,
					d.log_reuse_wait_desc,
					d.recovery_model_desc,
					last_log_backup		= (SELECT MAX(bs.backup_finish_date) FROM msdb.dbo.backupset AS bs
										   WHERE bs.database_name = d.name AND bs.type = 'L'),
					d.is_published, d.is_subscribed, d.is_merge_published, d.is_distributor, d.is_cdc_enabled,
					hint				= CASE d.log_reuse_wait_desc
											  WHEN N'NOTHING'				THEN N'차단 없음'
											  WHEN N'CHECKPOINT'			THEN N'체크포인트 대기 - 일시적'
											  WHEN N'LOG_BACKUP'			THEN N'로그 백업 필요 - last_log_backup 확인'
											  WHEN N'ACTIVE_TRANSACTION'	THEN N'[D1] / [D3] 결과의 세션이 원인'
											  WHEN N'REPLICATION'			THEN N'복제 Log Reader 지연'
											  WHEN N'AVAILABILITY_REPLICA'	THEN N'AG 보조 복제본 지연 - uspPerfHealth [F]'
											  WHEN N'DATABASE_MIRRORING'	THEN N'미러링 지연'
											  ELSE N'문서 확인: ' + d.log_reuse_wait_desc END
			FROM	sys.databases AS d
			WHERE	d.database_id = @DbId;

			IF @Reuse = N'LOG_BACKUP'
				SELECT TOP (5)
						[section]	= N'D5-2',
						bs.backup_finish_date,
						minutes_ago	= DATEDIFF(MINUTE, bs.backup_finish_date, GETDATE()),
						size_mb		= CAST(bs.backup_size / 1048576.0 AS DECIMAL(12,2))
				FROM	msdb.dbo.backupset AS bs
				WHERE	bs.database_name = @DatabaseName AND bs.type = 'L'
				ORDER BY bs.backup_finish_date DESC;
		END

		/*==========================================================================================
		  [D6] 쓰기 SP 의 대기 성분 - total_elapsed - total_worker 가 크고 writes 가 많으면 잠금/로그 flush 대기
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D6') = 1
		BEGIN
			PRINT N'=== [D6] DRILL: 쓰기 SP 의 대기 성분 (상위 30) ===';
			SELECT	TOP (30)
					[section]		= N'D6',
					proc_name		= OBJECT_NAME(ps.object_id, ps.database_id),
					ps.execution_count,
					avg_elapsed_ms	= CAST(ps.total_elapsed_time / 1000.0 / NULLIF(ps.execution_count, 0) AS DECIMAL(18,3)),
					avg_cpu_ms		= CAST(ps.total_worker_time / 1000.0 / NULLIF(ps.execution_count, 0) AS DECIMAL(18,3)),
					avg_wait_ms		= CAST((ps.total_elapsed_time - ps.total_worker_time) / 1000.0 / NULLIF(ps.execution_count, 0) AS DECIMAL(18,3)),
					wait_pct		= CAST(100.0 * (ps.total_elapsed_time - ps.total_worker_time) / NULLIF(ps.total_elapsed_time, 0) AS DECIMAL(5,2)),
					avg_writes		= ps.total_logical_writes / NULLIF(ps.execution_count, 0),
					total_writes	= ps.total_logical_writes,
					note			= CASE WHEN 100.0 * (ps.total_elapsed_time - ps.total_worker_time) / NULLIF(ps.total_elapsed_time, 0) > 70
											AND ps.total_logical_writes > 0
										   THEN N'대기 성분 70% 초과 - 잠금(uspPerfLocking) 또는 로그 flush(uspPerfIo [D5]) 확인'
										   ELSE N'' END
			FROM	sys.dm_exec_procedure_stats AS ps
			WHERE	ps.database_id = @DbId
			AND		ps.total_logical_writes > 0
			AND		(@ProcFilter IS NULL OR OBJECT_NAME(ps.object_id, ps.database_id) LIKE @ProcFilter)
			ORDER BY ps.total_elapsed_time - ps.total_worker_time DESC;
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
EXEC dbo.uspPerfTransactionLog N'AdventureWorks2017'
EXEC dbo.uspPerfTransactionLog N'AdventureWorks2017', N'DRILL'
*/
