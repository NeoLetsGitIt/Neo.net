-- [Performance] 11 연결 / 세션 / 처리량
--   "DB 가 느린 것인가, 클라이언트가 못 받아가는 것인가" 를 가른다.
--   여러 앱 서버가 커넥션 풀로 붙는 구조에서 한 대가 풀을 잘못 쓰면 DB 는 멀쩡한데 그 서버만 밀린다.
--   [수집]  A~E   : 연결 요약 / 세션 상태 / 처리량 카운터 / 네트워크 대기 / 연결 속성
--   [DRILL] D1~D6 : 호스트 상세 / 네트워크 지연 세션 / 풀 누수 / 로그인 폭주 / 세션 자원 순위 / 연결 오류 이력
CREATE PROCEDURE [dbo].[uspPerfSession]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB). [C] 카운터 인스턴스
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
	@Host			SYSNAME			= NULL		-- [D1] 호스트. NULL = 연결이 가장 많은 호스트 자동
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
		PRINT N'===== [11] 연결/세션 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 연결 요약 - 호스트 / 프로그램 / 로그인별
		      서버 대수 × 풀 크기 만큼의 연결이 안정적으로 유지돼야 정상. 특정 호스트만 튀면 풀 설정/재연결 루프 의심
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 호스트/프로그램별 연결 수 ===';
			SELECT	[section]		= N'A',
					host			= ISNULL(s.host_name, N'(null)'),
					program			= ISNULL(s.program_name, N'(null)'),
					login			= s.login_name,
					connections		= COUNT(*),
					running			= SUM(CASE WHEN s.status = N'running'   THEN 1 ELSE 0 END),
					runnable		= SUM(CASE WHEN s.status = N'runnable'  THEN 1 ELSE 0 END),
					suspended		= SUM(CASE WHEN s.status = N'suspended' THEN 1 ELSE 0 END),
					sleeping		= SUM(CASE WHEN s.status = N'sleeping'  THEN 1 ELSE 0 END),
					with_open_tran	= SUM(CASE WHEN s.open_transaction_count > 0 THEN 1 ELSE 0 END),
					blocked			= SUM(CASE WHEN r.blocking_session_id > 0 THEN 1 ELSE 0 END),
					total_cpu_sec	= CAST(SUM(s.cpu_time) / 1000.0 AS DECIMAL(18,1)),
					total_reads		= SUM(s.logical_reads),
					oldest_login	= MIN(s.login_time),
					newest_login	= MAX(s.login_time)
			FROM	sys.dm_exec_sessions AS s
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = s.session_id
			WHERE	s.is_user_process = 1
			GROUP BY s.host_name, s.program_name, s.login_name
			ORDER BY COUNT(*) DESC;
		END

		/*==========================================================================================
		  [B] 세션 상태 분포 - running+runnable >> 코어 수 = CPU 압박, suspended 많음 = 대기,
		      sleeping + 열린 트랜잭션 = 앱 결함 (uspPerfTransactionLog [D3])
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] 세션 상태 분포 ===';
			SELECT	[section]		= N'B',
					s.status,
					sessions		= COUNT(*),
					with_open_tran	= SUM(CASE WHEN s.open_transaction_count > 0 THEN 1 ELSE 0 END),
					avg_idle_sec	= AVG(DATEDIFF(SECOND, s.last_request_end_time, GETDATE())),
					max_idle_sec	= MAX(DATEDIFF(SECOND, s.last_request_end_time, GETDATE()))
			FROM	sys.dm_exec_sessions AS s
			WHERE	s.is_user_process = 1
			GROUP BY s.status
			ORDER BY COUNT(*) DESC;

			PRINT N'--- [B-2] 대기 중인 요청 요약 ---';
			SELECT	[section]		= N'B-2',
					wait_type		= ISNULL(r.wait_type, N'(실행 중)'),
					requests		= COUNT(*),
					avg_wait_ms		= AVG(r.wait_time),
					max_wait_ms		= MAX(r.wait_time),
					blocked_by_any	= SUM(CASE WHEN r.blocking_session_id > 0 THEN 1 ELSE 0 END)
			FROM	sys.dm_exec_requests AS r
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = r.session_id
			WHERE	s.is_user_process = 1
			AND		r.session_id <> @@SPID
			GROUP BY r.wait_type
			ORDER BY COUNT(*) DESC;
		END

		/*==========================================================================================
		  [C] 처리량 / 연결 카운터 (누적) - 구간 비율은 uspPerfSnapshotDelta
		      Logins/sec 가 Batch Requests/sec 에 비해 크면 커넥션 풀링이 깨진 것
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] 처리량 / 연결 카운터 ===';
			SELECT	[section]		= N'C',
					object_name		= RTRIM(object_name),
					counter_name	= RTRIM(counter_name),
					instance_name	= RTRIM(instance_name),
					cntr_value
			FROM	sys.dm_os_performance_counters
			WHERE	counter_name IN (N'User Connections', N'Logins/sec', N'Logouts/sec',
									 N'Connection Reset/sec', N'Batch Requests/sec',
									 N'Transactions/sec', N'Processes blocked',
									 N'Active Temp Tables', N'Logical Connections')
			AND		RTRIM(instance_name) IN (N'', N'_Total', @DatabaseName)
			ORDER BY counter_name, instance_name;
		END

		/*==========================================================================================
		  [D] 네트워크 관련 대기 - ASYNC_NETWORK_IO 는 대부분 "클라이언트가 결과를 빨리 못 읽어감"
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] 네트워크 대기 ===';
			SELECT	[section]	= N'D',
					ws.wait_type, ws.waiting_tasks_count,
					wait_sec	= CAST(ws.wait_time_ms / 1000.0 AS DECIMAL(18,1)),
					avg_wait_ms	= CAST(1.0 * ws.wait_time_ms / NULLIF(ws.waiting_tasks_count, 0) AS DECIMAL(18,3)),
					max_wait_ms	= ws.max_wait_time_ms
			FROM	sys.dm_os_wait_stats AS ws
			WHERE	ws.wait_type IN (N'ASYNC_NETWORK_IO', N'NETWORK_IO', N'EXTERNAL_SCRIPT_NETWORK_IO',
									 N'PREEMPTIVE_OS_WRITEFILE', N'RESOURCE_GOVERNOR_IDLE')
			ORDER BY ws.wait_time_ms DESC;
		END

		/*==========================================================================================
		  [E] 연결 속성 - 패킷 크기 / 프로토콜 / 암호화
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] 연결 속성 분포 ===';
			SELECT	[section]		= N'E',
					c.net_transport,
					c.protocol_type,
					protocol_ver	= c.protocol_version,
					c.net_packet_size,
					c.encrypt_option,
					c.auth_scheme,
					connections		= COUNT(*),
					hosts			= COUNT(DISTINCT s.host_name),
					avg_reads		= AVG(c.num_reads),
					avg_writes		= AVG(c.num_writes)
			FROM	sys.dm_exec_connections AS c
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = c.session_id
			WHERE	s.is_user_process = 1
			GROUP BY c.net_transport, c.protocol_type, c.protocol_version,
					 c.net_packet_size, c.encrypt_option, c.auth_scheme
			ORDER BY COUNT(*) DESC;
		END

		/*==========================================================================================
		  [D1] 특정 호스트의 연결 상세 - [A] 에서 이상한 호스트를 발견했을 때
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			IF @Host IS NULL
				SELECT TOP (1) @Host = s.host_name
				FROM	sys.dm_exec_sessions AS s
				WHERE	s.is_user_process = 1 AND s.host_name IS NOT NULL
				GROUP BY s.host_name
				ORDER BY COUNT(*) DESC;

			PRINT N'=== [D1] DRILL: 호스트별 연결 상세 (대상 호스트 = ' + ISNULL(@Host, N'(없음)') + N') ===';
			SELECT	[section]		= N'D1',
					s.session_id, s.login_time, s.status,
					idle_sec		= DATEDIFF(SECOND, s.last_request_end_time, GETDATE()),
					s.open_transaction_count,
					s.cpu_time, s.logical_reads, s.reads, s.writes,
					s.memory_usage,
					c.client_net_address, c.local_net_address, c.net_transport, c.net_packet_size,
					s.program_name, s.login_name,
					request_status	= r.status,
					r.command, r.wait_type, r.blocking_session_id,
					current_proc	= OBJECT_NAME(st.objectid, st.dbid),
					last_sql		= SUBSTRING(ISNULL(st.text, bt.text), 1, 400)
			FROM	sys.dm_exec_sessions AS s
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = s.session_id
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = s.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
			WHERE	s.is_user_process = 1
			AND		s.host_name = @Host
			ORDER BY s.session_id;
		END

		/*==========================================================================================
		  [D2] ASYNC_NETWORK_IO 를 겪는 세션 - 여기 나오는 호스트/프로그램이 앱 측 수신 코드를 손봐야 할 대상
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 네트워크 대기 세션 ===';
			SELECT	[section]	= N'D2',
					wt.session_id, wt.wait_type,
					wait_ms		= wt.wait_duration_ms,
					host		= s.host_name,
					program		= s.program_name,
					client_ip	= c.client_net_address,
					proc_name	= OBJECT_NAME(st.objectid, st.dbid),
					rows_so_far	= r.row_count,
					r.command, r.status,
					stmt		= SUBSTRING(st.text, 1, 400)
			FROM	sys.dm_os_waiting_tasks AS wt
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = wt.session_id
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = wt.session_id
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = wt.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	wt.wait_type = N'ASYNC_NETWORK_IO'
			ORDER BY wt.wait_duration_ms DESC;

			PRINT N'--- [D2-2] 세션 누적 기준 네트워크 대기 상위 ---';
			SELECT TOP (20)
					[section]		= N'D2-2',
					sws.session_id,
					host			= s.host_name,
					program			= s.program_name,
					wait_sec		= CAST(sws.wait_time_ms / 1000.0 AS DECIMAL(18,2)),
					waits			= sws.waiting_tasks_count,
					avg_wait_ms		= CAST(1.0 * sws.wait_time_ms / NULLIF(sws.waiting_tasks_count, 0) AS DECIMAL(18,3)),
					max_wait_ms		= sws.max_wait_time_ms,
					session_age_min	= DATEDIFF(MINUTE, s.login_time, GETDATE())
			FROM	sys.dm_exec_session_wait_stats AS sws
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = sws.session_id
			WHERE	sws.wait_type = N'ASYNC_NETWORK_IO'
			ORDER BY sws.wait_time_ms DESC;
		END

		/*==========================================================================================
		  [D3] 커넥션 풀 누수 의심 - 5분 이상 유휴인데 살아있는 연결
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: 장기 유휴 세션 (5분 이상) ===';
			SELECT	[section]		= N'D3',
					s.session_id,
					idle_sec		= DATEDIFF(SECOND, s.last_request_end_time, GETDATE()),
					session_age_min	= DATEDIFF(MINUTE, s.login_time, GETDATE()),
					s.status,
					s.open_transaction_count,
					host			= s.host_name,
					program			= s.program_name,
					login			= s.login_name,
					client_ip		= c.client_net_address,
					s.cpu_time, s.logical_reads,
					last_sql		= SUBSTRING(bt.text, 1, 400)
			FROM	sys.dm_exec_sessions AS s
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = s.session_id
			OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
			WHERE	s.is_user_process = 1
			AND		s.status = N'sleeping'
			AND		DATEDIFF(SECOND, s.last_request_end_time, GETDATE()) > 300
			ORDER BY DATEDIFF(SECOND, s.last_request_end_time, GETDATE()) DESC;
		END

		/*==========================================================================================
		  [D4] 짧은 수명 연결 - 최근 1분 내 생성된 세션이 많으면 매 요청마다 연결을 새로 맺는 것 (풀링 미사용)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 최근 1분 내 생성된 연결 ===';
			SELECT	[section]		= N'D4',
					host			= ISNULL(s.host_name, N'(null)'),
					program			= ISNULL(s.program_name, N'(null)'),
					new_sessions	= COUNT(*),
					oldest			= MIN(s.login_time),
					newest			= MAX(s.login_time)
			FROM	sys.dm_exec_sessions AS s
			WHERE	s.is_user_process = 1
			AND		s.login_time > DATEADD(MINUTE, -1, GETDATE())
			GROUP BY s.host_name, s.program_name
			ORDER BY COUNT(*) DESC;
		END

		/*==========================================================================================
		  [D5] 세션별 자원 소모 순위 (누적)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: 세션 자원 소모 상위 25 ===';
			SELECT TOP (25)
					[section]		= N'D5',
					s.session_id,
					host			= s.host_name,
					program			= s.program_name,
					cpu_sec			= CAST(s.cpu_time / 1000.0 AS DECIMAL(18,2)),
					elapsed_sec		= CAST(s.total_elapsed_time / 1000.0 AS DECIMAL(18,2)),
					s.logical_reads, s.reads, s.writes,
					memory_mb		= CAST(s.memory_usage * 8 / 1024.0 AS DECIMAL(12,2)),
					s.row_count,
					session_age_min	= DATEDIFF(MINUTE, s.login_time, GETDATE()),
					s.status, s.open_transaction_count,
					last_sql		= SUBSTRING(bt.text, 1, 300)
			FROM	sys.dm_exec_sessions AS s
			LEFT JOIN sys.dm_exec_connections AS c ON c.session_id = s.session_id
			OUTER APPLY sys.dm_exec_sql_text(c.most_recent_sql_handle) AS bt
			WHERE	s.is_user_process = 1
			ORDER BY s.cpu_time DESC;
		END

		/*==========================================================================================
		  [D6] 연결 오류 / 재시도 이력 (링버퍼) - "가끔 끊긴다" 는 신고가 들어올 때 여기부터
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D6') = 1
		BEGIN
			PRINT N'=== [D6] DRILL: 최근 연결 오류 이력 ===';
			DECLARE @MsTicks BIGINT = (SELECT ms_ticks FROM sys.dm_os_sys_info);

			SELECT TOP (40)
					[section]		= N'D6',
					event_time		= DATEADD(MS, -1 * (@MsTicks - rb.timestamp), GETDATE()),
					record_type		= x.rec.value('(/Record/ConnectivityTraceRecord/RecordType)[1]', 'nvarchar(50)'),
					error_code		= x.rec.value('(/Record/ConnectivityTraceRecord/SniConsumerError)[1]', 'int'),
					state			= x.rec.value('(/Record/ConnectivityTraceRecord/State)[1]', 'int'),
					remote_host		= x.rec.value('(/Record/ConnectivityTraceRecord/RemoteHost)[1]', 'nvarchar(50)'),
					remote_port		= x.rec.value('(/Record/ConnectivityTraceRecord/RemotePort)[1]', 'int'),
					local_host		= x.rec.value('(/Record/ConnectivityTraceRecord/LocalHost)[1]', 'nvarchar(50)'),
					spid			= x.rec.value('(/Record/ConnectivityTraceRecord/Spid)[1]', 'int'),
					total_login_ms	= x.rec.value('(/Record/ConnectivityTraceRecord/TotalLoginTimeInMilliseconds)[1]', 'int'),
					login_task_ms	= x.rec.value('(/Record/ConnectivityTraceRecord/LoginTaskEnqueuedInMilliseconds)[1]', 'int')
			FROM	sys.dm_os_ring_buffers AS rb
			CROSS APPLY (SELECT CONVERT(XML, rb.record)) AS x(rec)
			WHERE	rb.ring_buffer_type = N'RING_BUFFER_CONNECTIVITY'
			ORDER BY rb.timestamp DESC;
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
EXEC dbo.uspPerfSession N'AdventureWorks2017'
EXEC dbo.uspPerfSession N'AdventureWorks2017', N'DRILL'
EXEC dbo.uspPerfSession @Section = N'D1', @Host = N'MYPC'
*/
