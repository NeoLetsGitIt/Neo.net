-- [Performance] 05 대기 통계 (Wait Statistics) ★ 진단의 나침반
--   "SQL Server 가 무엇을 기다리느라 느린가". 여기서 1위로 나온 대기 유형이 다음에 볼 프로시저를 정해준다.
--   [수집]  A~D   : 누적 대기 / ★구간 델타 대기 / 현재 대기 / 세션별 대기
--   [DRILL] D1~D4 : 특정 대기 추적 / 대기 카테고리 요약 / SP 실행 중 세션 대기 / 대기 유형 사전
--   ★ [B] 는 @SampleSeconds 동안 WAITFOR 로 기다린 뒤 차이를 계산한다 (DBCC SQLPERF 초기화 없음, 라이브 안전).
--   대기 유형 → 다음 프로시저
--     SOS_SCHEDULER_YIELD / CX*            → uspPerfCpu
--     RESOURCE_SEMAPHORE / PAGEIOLATCH_*   → uspPerfMemory / uspPerfIo
--     WRITELOG / LOGBUFFER                 → uspPerfIo / uspPerfTransactionLog
--     LCK_M_*                              → uspPerfLocking
--     PAGELATCH_* (2:1:1 등)               → uspPerfTempDb / uspPerfIndex
--     THREADPOOL / ASYNC_NETWORK_IO        → uspPerfCpu [E] / uspPerfSession
CREATE PROCEDURE [dbo].[uspPerfWaits]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB). 현재는 표시용
	@Section		NVARCHAR(200)	= NULL,		-- NULL = 수집 섹션(A~D), 'ALL', 'DRILL', 'A,C,D1'
	@SampleSeconds	INT				= 30,		-- [B] 구간 델타 측정 길이 (1~3600 초)
	@TargetWait		NVARCHAR(60)	= NULL,		-- [D1] 추적할 대기 유형. NULL = 지금 가장 오래 기다리는 유형 자동 선정
	@ProcFilter		NVARCHAR(200)	= NULL		-- [D3] SP 이름 패턴. NULL = SP 안에서 실행 중인 모든 세션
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

	IF @SampleSeconds IS NULL OR @SampleSeconds NOT BETWEEN 1 AND 3600
	BEGIN
		RAISERROR(N'@SampleSeconds 는 1~3600 사이여야 합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END

	-- 무해한 대기 목록 (모든 섹션 공통 제외)
	DECLARE @Ignore TABLE (wait_type NVARCHAR(60) COLLATE DATABASE_DEFAULT PRIMARY KEY);
	INSERT INTO @Ignore (wait_type) SELECT wait_type FROM dbo.ufnPerfIgnoredWaitTypes();

	BEGIN TRY
		PRINT N'===== [05] 대기 통계 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 누적 대기 TOP (인스턴스 시작 이후) - 장기 경향
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 누적 대기 TOP 25 ===';
			;WITH w AS (
				SELECT	ws.wait_type,
						ws.waiting_tasks_count,
						wait_ms		= ws.wait_time_ms,
						resource_ms	= ws.wait_time_ms - ws.signal_wait_time_ms,
						signal_ms	= ws.signal_wait_time_ms,
						ws.max_wait_time_ms
				FROM	sys.dm_os_wait_stats AS ws
				WHERE	ws.wait_type COLLATE DATABASE_DEFAULT NOT IN (SELECT wait_type FROM @Ignore)
				AND		ws.waiting_tasks_count > 0
			)
			SELECT TOP (25)
					[section]		= N'A',
					w.wait_type,
					waiting_tasks	= w.waiting_tasks_count,
					wait_sec		= CAST(w.wait_ms / 1000.0 AS DECIMAL(18,1)),
					resource_sec	= CAST(w.resource_ms / 1000.0 AS DECIMAL(18,1)),
					signal_sec		= CAST(w.signal_ms / 1000.0 AS DECIMAL(18,1)),
					avg_wait_ms		= CAST(1.0 * w.wait_ms / NULLIF(w.waiting_tasks_count, 0) AS DECIMAL(18,2)),
					max_wait_ms		= w.max_wait_time_ms,
					pct				= CAST(100.0 * w.wait_ms / NULLIF(SUM(w.wait_ms) OVER (), 0) AS DECIMAL(5,2)),
					cum_pct			= CAST(100.0 * SUM(w.wait_ms) OVER (ORDER BY w.wait_ms DESC ROWS UNBOUNDED PRECEDING)
										   / NULLIF(SUM(w.wait_ms) OVER (), 0) AS DECIMAL(5,2))
			FROM	w
			ORDER BY w.wait_ms DESC;
		END

		/*==========================================================================================
		  ★ [B] 구간 델타 대기 - 지금 이 @SampleSeconds 초 동안만의 병목
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] 구간 델타 대기 (' + CAST(@SampleSeconds AS NVARCHAR(10)) + N'초 측정) ===';

			DECLARE @Snap1 TABLE (wait_type NVARCHAR(60) COLLATE DATABASE_DEFAULT PRIMARY KEY, waiting_tasks_count BIGINT,
								  wait_time_ms BIGINT, signal_wait_time_ms BIGINT);
			INSERT INTO @Snap1
			SELECT	wait_type, waiting_tasks_count, wait_time_ms, signal_wait_time_ms
			FROM	sys.dm_os_wait_stats
			WHERE	wait_type COLLATE DATABASE_DEFAULT NOT IN (SELECT wait_type FROM @Ignore);

			DECLARE @Delay CHAR(8) = CONVERT(CHAR(8), DATEADD(SECOND, @SampleSeconds, CAST('00:00:00' AS TIME)), 108);
			WAITFOR DELAY @Delay;

			;WITH s2 AS (
				SELECT	wait_type, waiting_tasks_count, wait_time_ms, signal_wait_time_ms
				FROM	sys.dm_os_wait_stats
				WHERE	wait_type COLLATE DATABASE_DEFAULT NOT IN (SELECT wait_type FROM @Ignore)
			),
			d AS (
				SELECT	s2.wait_type,
						d_tasks		= s2.waiting_tasks_count - ISNULL(s1.waiting_tasks_count, 0),
						d_wait		= s2.wait_time_ms        - ISNULL(s1.wait_time_ms, 0),
						d_signal	= s2.signal_wait_time_ms - ISNULL(s1.signal_wait_time_ms, 0)
				FROM	s2
				-- DMV 의 wait_type 과 테이블 변수의 데이터 정렬을 맞춘다
				LEFT JOIN @Snap1 AS s1 ON s1.wait_type = s2.wait_type COLLATE DATABASE_DEFAULT
			)
			SELECT TOP (25)
					[section]			= N'B',
					d.wait_type,
					waits_in_window		= d.d_tasks,
					wait_sec			= CAST(d.d_wait / 1000.0 AS DECIMAL(18,2)),
					resource_sec		= CAST((d.d_wait - d.d_signal) / 1000.0 AS DECIMAL(18,2)),
					signal_sec			= CAST(d.d_signal / 1000.0 AS DECIMAL(18,2)),
					avg_wait_ms			= CAST(1.0 * d.d_wait / NULLIF(d.d_tasks, 0) AS DECIMAL(18,2)),
					pct_of_window		= CAST(100.0 * d.d_wait / NULLIF(SUM(d.d_wait) OVER (), 0) AS DECIMAL(5,2)),
					-- 코어 전체가 구간 내내 쓸 수 있었던 시간 대비 비중
					wait_per_core_pct	= CAST(100.0 * d.d_wait
											   / NULLIF(@SampleSeconds * 1000.0 * (SELECT cpu_count FROM sys.dm_os_sys_info), 0) AS DECIMAL(9,2)),
					next_proc			= CASE
											  WHEN d.wait_type LIKE N'LCK[_]M[_]%'				THEN N'→ uspPerfLocking'
											  WHEN d.wait_type = N'SOS_SCHEDULER_YIELD'			THEN N'→ uspPerfCpu'
											  WHEN d.wait_type LIKE N'CX%'						THEN N'→ uspPerfCpu [D3] 병렬'
											  WHEN d.wait_type LIKE N'PAGEIOLATCH%'				THEN N'→ uspPerfIo / uspPerfMemory'
											  WHEN d.wait_type IN (N'WRITELOG', N'LOGBUFFER')	THEN N'→ uspPerfTransactionLog / uspPerfIo [D5]'
											  WHEN d.wait_type LIKE N'PAGELATCH%'				THEN N'→ uspPerfTempDb / uspPerfIndex'
											  WHEN d.wait_type LIKE N'RESOURCE_SEMAPHORE%'		THEN N'→ uspPerfMemory [D3]'
											  WHEN d.wait_type = N'THREADPOOL'					THEN N'→ uspPerfCpu [E] / uspPerfSession'
											  WHEN d.wait_type = N'ASYNC_NETWORK_IO'			THEN N'→ uspPerfSession'
											  WHEN d.wait_type LIKE N'LATCH[_]%'				THEN N'→ uspPerfIndex / uspPerfTempDb'
											  WHEN d.wait_type = N'CMEMTHREAD'					THEN N'→ uspPerfMemory'
											  ELSE N'' END
			FROM	d
			WHERE	d.d_wait > 0
			ORDER BY d.d_wait DESC;
		END

		/*==========================================================================================
		  [C] 지금 대기 중인 태스크 - 순간 스냅샷
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] 현재 대기 중인 태스크 ===';
			SELECT	[section]	= N'C',
					wt.session_id,
					wt.wait_type,
					wait_ms		= wt.wait_duration_ms,
					blocker		= wt.blocking_session_id,
					wt.resource_description,
					proc_name	= OBJECT_NAME(st.objectid, st.dbid),
					r.command, r.status,
					r.open_transaction_count,
					host		= s.host_name,
					program		= s.program_name,
					db			= DB_NAME(r.database_id),
					stmt		= SUBSTRING(st.text, ISNULL(r.statement_start_offset, 0) / 2 + 1,
									  (CASE WHEN ISNULL(r.statement_end_offset, -1) = -1 THEN DATALENGTH(st.text)
											ELSE r.statement_end_offset END - ISNULL(r.statement_start_offset, 0)) / 2 + 1)
			FROM	sys.dm_os_waiting_tasks AS wt
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = wt.session_id
			LEFT JOIN sys.dm_exec_sessions AS s ON s.session_id = wt.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	wt.session_id > 50
			AND		wt.session_id <> @@SPID
			AND		wt.wait_type COLLATE DATABASE_DEFAULT NOT IN (SELECT wait_type FROM @Ignore)
			ORDER BY wt.wait_duration_ms DESC;
		END

		/*==========================================================================================
		  [D] 세션별 누적 대기 - 어느 애플리케이션/호스트가 무엇을 기다리는지
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] 활성 세션 상위 대기 (호스트/프로그램별 집계) ===';
			SELECT TOP (30)
					[section]		= N'D',
					host			= s.host_name,
					program			= s.program_name,
					login			= s.login_name,
					sws.wait_type,
					sessions		= COUNT(DISTINCT sws.session_id),
					waiting_tasks	= SUM(sws.waiting_tasks_count),
					wait_sec		= CAST(SUM(sws.wait_time_ms) / 1000.0 AS DECIMAL(18,2)),
					avg_wait_ms		= CAST(1.0 * SUM(sws.wait_time_ms) / NULLIF(SUM(sws.waiting_tasks_count), 0) AS DECIMAL(18,2)),
					max_wait_ms		= MAX(sws.max_wait_time_ms)
			FROM	sys.dm_exec_session_wait_stats AS sws
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = sws.session_id
			WHERE	s.is_user_process = 1
			AND		sws.wait_type COLLATE DATABASE_DEFAULT NOT IN (SELECT wait_type FROM @Ignore)
			GROUP BY s.host_name, s.program_name, s.login_name, sws.wait_type
			ORDER BY SUM(sws.wait_time_ms) DESC;
		END

		/*==========================================================================================
		  [D1] 특정 대기 유형 추적 - 그 대기를 지금 겪고 있는 세션 / 문장 / 자원
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			IF @TargetWait IS NULL
				SELECT TOP (1) @TargetWait = wt.wait_type
				FROM	sys.dm_os_waiting_tasks AS wt
				WHERE	wt.session_id > 50
				AND		wt.session_id <> @@SPID
				AND		wt.wait_type COLLATE DATABASE_DEFAULT NOT IN (SELECT wait_type FROM @Ignore)
				ORDER BY wt.wait_duration_ms DESC;

			PRINT N'=== [D1] DRILL: 특정 대기 유형 겪는 세션 (' + ISNULL(@TargetWait, N'현재 대기 없음') + N') ===';

			SELECT	[section]	= N'D1',
					wt.session_id,
					wt.exec_context_id,
					wt.wait_type,
					wait_ms		= wt.wait_duration_ms,
					blocker		= wt.blocking_session_id,
					wt.resource_description,
					proc_name	= OBJECT_NAME(st.objectid, st.dbid),
					stmt_offset	= r.statement_start_offset / 2 + 1,
					r.command, r.status, r.open_transaction_count,
					tran_begin	= tat.transaction_begin_time,
					tran_sec	= DATEDIFF(SECOND, tat.transaction_begin_time, GETDATE()),
					host		= s.host_name,
					program		= s.program_name,
					stmt		= SUBSTRING(st.text, ISNULL(r.statement_start_offset, 0) / 2 + 1,
									  (CASE WHEN ISNULL(r.statement_end_offset, -1) = -1 THEN DATALENGTH(st.text)
											ELSE r.statement_end_offset END - ISNULL(r.statement_start_offset, 0)) / 2 + 1),
					query_plan	= qp.query_plan
			FROM	sys.dm_os_waiting_tasks AS wt
			LEFT JOIN sys.dm_exec_requests AS r ON r.session_id = wt.session_id
			LEFT JOIN sys.dm_exec_sessions AS s ON s.session_id = wt.session_id
			LEFT JOIN sys.dm_tran_session_transactions AS tst ON tst.session_id = wt.session_id
			LEFT JOIN sys.dm_tran_active_transactions AS tat ON tat.transaction_id = tst.transaction_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			OUTER APPLY sys.dm_exec_query_plan(r.plan_handle) AS qp
			WHERE	wt.wait_type = @TargetWait
			ORDER BY wt.wait_duration_ms DESC;
		END

		/*==========================================================================================
		  [D2] 대기 카테고리 요약 - 누적 대기를 "어느 자원인가" 로 묶는다 (보고용 한 장 요약)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 대기 카테고리 요약 ===';
			;WITH w AS (
				SELECT	ws.wait_type, ws.wait_time_ms, ws.waiting_tasks_count,
						category = CASE
									   WHEN ws.wait_type LIKE N'LCK[_]M[_]%'			THEN N'01.잠금(Blocking)'
									   WHEN ws.wait_type LIKE N'PAGEIOLATCH%'			THEN N'02.데이터 I/O'
									   WHEN ws.wait_type IN (N'WRITELOG', N'LOGBUFFER', N'LOGMGR_RESERVE_APPEND')
																						THEN N'03.로그 쓰기'
									   WHEN ws.wait_type LIKE N'PAGELATCH%'				THEN N'04.페이지 래치(경합)'
									   WHEN ws.wait_type LIKE N'LATCH[_]%'				THEN N'05.비페이지 래치'
									   WHEN ws.wait_type = N'SOS_SCHEDULER_YIELD'		THEN N'06.CPU 스케줄링'
									   WHEN ws.wait_type LIKE N'CX%'					THEN N'07.병렬성'
									   WHEN ws.wait_type LIKE N'RESOURCE_SEMAPHORE%'	THEN N'08.메모리 그랜트'
									   WHEN ws.wait_type = N'THREADPOOL'				THEN N'09.워커 고갈'
									   WHEN ws.wait_type = N'ASYNC_NETWORK_IO'			THEN N'10.클라이언트 수신 지연'
									   WHEN ws.wait_type LIKE N'PREEMPTIVE%'			THEN N'11.외부 호출'
									   WHEN ws.wait_type LIKE N'HADR%' OR ws.wait_type LIKE N'DBMIRROR%'
																						THEN N'12.가용성 그룹/미러링'
									   WHEN ws.wait_type LIKE N'BACKUP%'				THEN N'13.백업'
									   WHEN ws.wait_type LIKE N'TRAN_MARK%' OR ws.wait_type LIKE N'DTC%'
																						THEN N'14.분산 트랜잭션'
									   ELSE N'99.기타' END
				FROM	sys.dm_os_wait_stats AS ws
				WHERE	ws.wait_type COLLATE DATABASE_DEFAULT NOT IN (SELECT wait_type FROM @Ignore)
				AND		ws.waiting_tasks_count > 0
			)
			SELECT	[section]		= N'D2',
					w.category,
					wait_sec		= CAST(SUM(w.wait_time_ms) / 1000.0 AS DECIMAL(18,1)),
					waiting_tasks	= SUM(w.waiting_tasks_count),
					pct				= CAST(100.0 * SUM(w.wait_time_ms) / NULLIF(SUM(SUM(w.wait_time_ms)) OVER (), 0) AS DECIMAL(5,2)),
					-- 카테고리 안에서 대기 시간이 가장 긴 유형
					top_wait		= (SELECT TOP (1) w2.wait_type FROM w AS w2
									   WHERE w2.category = w.category ORDER BY w2.wait_time_ms DESC)
			FROM	w
			GROUP BY w.category
			ORDER BY SUM(w.wait_time_ms) DESC;
		END

		/*==========================================================================================
		  [D3] 지금 SP 를 실행 중인 세션의 대기 프로파일
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			PRINT N'=== [D3] DRILL: SP 실행 중 세션의 대기 ===';
			SELECT	[section]	= N'D3',
					r.session_id,
					proc_name	= OBJECT_NAME(st.objectid, st.dbid),
					r.wait_type, r.wait_time, r.last_wait_type,
					r.blocking_session_id,
					r.status, r.command,
					elapsed_ms	= r.total_elapsed_time,
					cpu_ms		= r.cpu_time,
					r.logical_reads, r.writes,
					r.open_transaction_count,
					host		= s.host_name,
					program		= s.program_name,
					stmt		= SUBSTRING(st.text, r.statement_start_offset / 2 + 1,
									  (CASE WHEN r.statement_end_offset = -1 THEN DATALENGTH(st.text)
											ELSE r.statement_end_offset END - r.statement_start_offset) / 2 + 1)
			FROM	sys.dm_exec_requests AS r
			JOIN	sys.dm_exec_sessions AS s ON s.session_id = r.session_id
			CROSS APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	s.is_user_process = 1
			AND		r.session_id <> @@SPID
			AND		st.objectid IS NOT NULL						-- SP/함수 안에서 실행 중인 요청만
			AND		(@ProcFilter IS NULL OR OBJECT_NAME(st.objectid, st.dbid) LIKE @ProcFilter)
			ORDER BY r.total_elapsed_time DESC;
		END

		/*==========================================================================================
		  [D4] 대기 유형 사전 - 자주 보게 될 항목만 추려 해석을 붙였다.
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 대기 유형 해석 사전 ===';
			SELECT	[section] = N'D4', x.wait_type, x.meaning, x.action
			FROM (VALUES
			 (N'LCK_M_U',				N'갱신(U) 잠금 대기 - UPDATE/DELETE 가 같은 행을 노림',			N'uspPerfLocking [B]/[D1] 블로킹 체인 / 트랜잭션 길이 단축'),
			 (N'LCK_M_X',				N'배타(X) 잠금 대기 - 쓰기끼리 충돌',							N'uspPerfLocking / 잠금 순서 점검'),
			 (N'LCK_M_S',				N'공유(S) 잠금 대기 - 읽기가 쓰기에 막힘',						N'RCSI 검토 또는 읽기 경로 분리'),
			 (N'LCK_M_RS_U',			N'범위 갱신 잠금 - SERIALIZABLE 범위 잠금',						N'격리수준/힌트 점검 (HOLDLOCK)'),
			 (N'LCK_M_IX',				N'의도 배타 잠금 대기 - 잠금 확대 또는 테이블 수준 충돌',		N'LOCK_ESCALATION 설정 확인 (uspPerfLocking [D4])'),
			 (N'SOS_SCHEDULER_YIELD',	N'CPU 퀀텀 소진 후 양보 - CPU 포화 신호',						N'uspPerfCpu [B]/[D1]'),
			 (N'CXPACKET',				N'병렬 분기 동기화',											N'uspPerfCpu [D3] / cost threshold 상향'),
			 (N'CXCONSUMER',			N'병렬 소비자 대기 (대개 무해)',								N'단독으로는 무시 가능'),
			 (N'PAGEIOLATCH_SH',		N'디스크에서 읽는 중 - 버퍼 미스',								N'uspPerfMemory [D2] 상주율 / uspPerfIo [A]'),
			 (N'WRITELOG',				N'로그 flush 대기 - 커밋이 디스크를 기다림',					N'uspPerfIo [D5] / uspPerfTransactionLog / 로그 디스크 분리'),
			 (N'LOGBUFFER',				N'로그 버퍼 자체가 모자람 - 커밋 폭주',							N'배치 커밋 검토 / 지연 내구성'),
			 (N'PAGELATCH_UP',			N'할당 페이지(PFS/GAM) 경합 - tempdb 또는 핫 페이지',			N'uspPerfTempDb [D]'),
			 (N'PAGELATCH_EX',			N'같은 페이지에 동시 삽입 - 마지막 페이지 경합',				N'uspPerfIndex [D4] / 키 설계'),
			 (N'RESOURCE_SEMAPHORE',	N'메모리 그랜트 대기',											N'uspPerfMemory [D3]'),
			 (N'THREADPOOL',			N'워커 스레드 고갈 - 신규 요청이 시작조차 못 함',				N'uspPerfCpu [E] / uspPerfSession / 블로킹 해소'),
			 (N'ASYNC_NETWORK_IO',		N'클라이언트가 결과를 가져가지 못함 (DB 문제 아닌 경우 많음)',	N'uspPerfSession [D2] / 앱 측 수신 코드'),
			 (N'CMEMTHREAD',			N'메모리 객체 경합 - 초고빈도 할당',							N'uspPerfMemory / 계획 캐시 오염 여부'),
			 (N'IO_COMPLETION',			N'정렬/스필 등 비데이터 I/O',									N'uspPerfTempDb [D2] 스필 / uspPerfQueryPlan'),
			 (N'PREEMPTIVE_OS_%',		N'OS/외부 호출 (인증, 파일, 링크드 서버)',						N'해당 외부 요소 점검')
			) AS x(wait_type, meaning, action);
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
EXEC dbo.uspPerfWaits @Section = N'A,C,D'						-- WAITFOR 없이
EXEC dbo.uspPerfWaits @Section = N'B', @SampleSeconds = 10		-- 10초 구간 델타
EXEC dbo.uspPerfWaits @Section = N'DRILL', @TargetWait = N'LCK_M_U'
*/
