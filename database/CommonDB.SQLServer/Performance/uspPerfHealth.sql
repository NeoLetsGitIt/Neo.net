-- [Performance] 13 서버 상태 / 오류 / 운영 작업
--   앞의 12개가 "빠른가" 라면 이건 "정상인가". 성능 저하의 상당수는 튜닝 대상이 아니라 사고다.
--   디스크가 차고, 백업이 밀리고, Job 이 실패하고, 복제가 지연되고, 페이지가 깨진다.
--   [수집]  A~G   : 볼륨 여유 / DB 상태 / 백업 / 무결성 검사 / Agent Job / AG·복제 / 에러로그
--   [DRILL] D1~D5 : 실패 Job 단계 / 백업 소요 추이 / 에러로그 성능 경고 / 파일 증가 여력 / 실행 중 관리 명령
--   권한: [E][D1] msdb, [G][D3] 에러로그(sysadmin/securityadmin). 권한이 없으면 메시지만 남기고 건너뛴다.
CREATE PROCEDURE [dbo].[uspPerfHealth]
	@DatabaseName	SYSNAME			= NULL,		-- 점검 대상 DB (NULL = 현재 DB). [D][D2] 대상
	@Section		NVARCHAR(200)	= NULL		-- NULL = 수집 섹션, 'ALL', 'DRILL', 'A,C,D1'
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

	DECLARE @Msg NVARCHAR(2048);

	BEGIN TRY
		PRINT N'===== [13] 상태/오류 / ' + @DatabaseName + N' / 수집 시각 : ' + CONVERT(NVARCHAR(30), SYSDATETIME(), 121) + N' =====';

		/*==========================================================================================
		  [A] 볼륨 여유 공간 - 가장 흔한 "갑자기 멈춤" 의 원인. 10% 미만이면 즉시 조치
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'A') = 1
		BEGIN
			PRINT N'=== [A] 볼륨 여유 공간 ===';
			SELECT DISTINCT
					[section]	= N'A',
					volume		= vs.volume_mount_point,
					vs.logical_volume_name,
					vs.file_system_type,
					total_gb	= CAST(vs.total_bytes / 1073741824.0 AS DECIMAL(12,1)),
					free_gb		= CAST(vs.available_bytes / 1073741824.0 AS DECIMAL(12,1)),
					free_pct	= CAST(100.0 * vs.available_bytes / NULLIF(vs.total_bytes, 0) AS DECIMAL(5,1)),
					verdict		= CASE WHEN 100.0 * vs.available_bytes / NULLIF(vs.total_bytes, 0) < 10 THEN N'!! 여유 10% 미만'
									   WHEN 100.0 * vs.available_bytes / NULLIF(vs.total_bytes, 0) < 20 THEN N'주의 (20% 미만)'
									   ELSE N'OK' END
			FROM	sys.master_files AS mf
			CROSS APPLY sys.dm_os_volume_stats(mf.database_id, mf.file_id) AS vs
			ORDER BY free_pct;
		END

		/*==========================================================================================
		  [B] 데이터베이스 상태 - ONLINE 이 아닌 DB, 의심스러운 설정
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'B') = 1
		BEGIN
			PRINT N'=== [B] 데이터베이스 상태 ===';
			SELECT	[section]	= N'B',
					d.name,
					d.state_desc,
					d.user_access_desc,
					d.recovery_model_desc,
					d.is_read_only,
					d.is_in_standby,
					d.is_cleanly_shutdown,
					d.log_reuse_wait_desc,
					d.is_auto_close_on,
					d.is_auto_shrink_on,
					d.page_verify_option_desc,
					d.is_encrypted,
					d.is_trustworthy_on,
					d.is_broker_enabled,
					d.is_cdc_enabled,
					d.is_published,
					d.is_subscribed,
					verdict		= CASE WHEN d.state_desc <> N'ONLINE'                         THEN N'!! ONLINE 아님'
									   WHEN d.page_verify_option_desc <> N'CHECKSUM'          THEN N'!! page_verify 가 CHECKSUM 이 아님'
									   WHEN d.is_auto_close_on = 1 OR d.is_auto_shrink_on = 1 THEN N'!! auto close/shrink'
									   WHEN d.user_access_desc <> N'MULTI_USER'               THEN N'주의: 접근 제한 상태'
									   ELSE N'OK' END
			FROM	sys.databases AS d
			ORDER BY CASE WHEN d.name = @DatabaseName THEN 0 WHEN d.state_desc <> N'ONLINE' THEN 1 ELSE 2 END, d.database_id;
		END

		/*==========================================================================================
		  [C] 백업 현황 - DB별 마지막 FULL / DIFF / LOG
		      FULL 복구 모델인데 로그 백업이 없으면 로그가 무한히 커진다 (uspPerfTransactionLog [A])
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'C') = 1
		BEGIN
			PRINT N'=== [C] DB별 마지막 백업 ===';
			BEGIN TRY
				;WITH b AS (
					SELECT	database_name = bs.database_name COLLATE DATABASE_DEFAULT, bs.type,
							last_time = MAX(bs.backup_finish_date)
					FROM	msdb.dbo.backupset AS bs
					GROUP BY bs.database_name, bs.type
				)
				SELECT	[section]	= N'C',
						db_name		= d.name,
						d.recovery_model_desc,
						d.state_desc,
						last_full	= MAX(CASE WHEN b.type = 'D' THEN b.last_time END),
						full_age_hr	= DATEDIFF(HOUR, MAX(CASE WHEN b.type = 'D' THEN b.last_time END), GETDATE()),
						last_diff	= MAX(CASE WHEN b.type = 'I' THEN b.last_time END),
						last_log	= MAX(CASE WHEN b.type = 'L' THEN b.last_time END),
						log_age_min	= DATEDIFF(MINUTE, MAX(CASE WHEN b.type = 'L' THEN b.last_time END), GETDATE()),
						verdict		= CASE
										  WHEN MAX(CASE WHEN b.type = 'D' THEN b.last_time END) IS NULL THEN N'!! 전체 백업 기록 없음'
										  WHEN DATEDIFF(HOUR, MAX(CASE WHEN b.type = 'D' THEN b.last_time END), GETDATE()) > 24 * 7
																										THEN N'!! 전체 백업 7일 초과'
										  WHEN d.recovery_model_desc = N'FULL'
											   AND MAX(CASE WHEN b.type = 'L' THEN b.last_time END) IS NULL
																										THEN N'!! FULL 모델인데 로그 백업 없음'
										  WHEN d.recovery_model_desc = N'FULL'
											   AND DATEDIFF(MINUTE, MAX(CASE WHEN b.type = 'L' THEN b.last_time END), GETDATE()) > 120
																										THEN N'!! 로그 백업 2시간 초과'
										  ELSE N'OK' END
				FROM	sys.databases AS d
				LEFT JOIN b ON b.database_name = d.name COLLATE DATABASE_DEFAULT
				WHERE	d.database_id <> 2
				GROUP BY d.name, d.recovery_model_desc, d.state_desc
				ORDER BY CASE WHEN d.name = @DatabaseName THEN 0 WHEN MAX(CASE WHEN b.type = 'D' THEN b.last_time END) IS NULL THEN 1 ELSE 2 END,
						 MAX(CASE WHEN b.type = 'D' THEN b.last_time END);
			END TRY
			BEGIN CATCH
				SET @Msg = ERROR_MESSAGE();
				PRINT N'  (msdb 접근 불가: ' + @Msg + N')';
			END CATCH
		END

		/*==========================================================================================
		  [D] 무결성 검사 - 대상 DB 의 마지막 CHECKDB 성공 시각
		      DBCC DBINFO 는 읽기 전용이고 가볍다 (CHECKDB 를 실행하는 것이 아니다). 1900-01-01 = 성공 기록 없음
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D') = 1
		BEGIN
			PRINT N'=== [D] 마지막 CHECKDB 성공 시각 (' + @DatabaseName + N') ===';
			BEGIN TRY
				CREATE TABLE #dbinfo (ParentObject NVARCHAR(255), [Object] NVARCHAR(255),
									  Field NVARCHAR(255), [Value] NVARCHAR(255));
				DECLARE @Dbcc NVARCHAR(400) = N'DBCC DBINFO(N''' + REPLACE(@DatabaseName, N'''', N'''''') + N''') WITH TABLERESULTS, NO_INFOMSGS';
				INSERT INTO #dbinfo
				EXEC (@Dbcc);

				;WITH v AS (
					SELECT	last_known_good = MAX(CASE WHEN Field = N'dbi_dbccLastKnownGood' THEN [Value] END)
					FROM	#dbinfo
				)
				SELECT	[section]			= N'D',
						db_name				= @DatabaseName,
						v.last_known_good,
						days_since_checkdb	= DATEDIFF(DAY, TRY_CONVERT(DATETIME, v.last_known_good), GETDATE()),
						verdict				= CASE WHEN v.last_known_good LIKE N'1900%' THEN N'!! CHECKDB 성공 기록 없음'
												   WHEN DATEDIFF(DAY, TRY_CONVERT(DATETIME, v.last_known_good), GETDATE()) > 14
																							THEN N'!! 2주 이상 무결성 검사 없음'
												   ELSE N'OK' END
				FROM	v;
				DROP TABLE #dbinfo;
			END TRY
			BEGIN CATCH
				SET @Msg = ERROR_MESSAGE();
				PRINT N'  (DBCC DBINFO 실행 불가: ' + @Msg + N')';
				IF OBJECT_ID(N'tempdb..#dbinfo') IS NOT NULL DROP TABLE #dbinfo;
			END CATCH

			PRINT N'--- [D-2] 손상 페이지 기록 (suspect_pages) ---';
			BEGIN TRY
				SELECT	[section]	= N'D-2',
						db_name		= DB_NAME(sp.database_id),
						sp.file_id, sp.page_id,
						event_kind	= CASE sp.event_type
										  WHEN 1 THEN N'823/824 오류 (복구 가능)'
										  WHEN 2 THEN N'잘못된 체크섬'
										  WHEN 3 THEN N'찢어진 페이지(torn page)'
										  WHEN 4 THEN N'복원됨'
										  WHEN 5 THEN N'복구됨'
										  WHEN 7 THEN N'DBCC 로 복구됨'
										  ELSE CAST(sp.event_type AS NVARCHAR(10)) END,
						sp.error_count,
						sp.last_update_date
				FROM	msdb.dbo.suspect_pages AS sp
				ORDER BY sp.last_update_date DESC;
			END TRY
			BEGIN CATCH
				SET @Msg = ERROR_MESSAGE();
				PRINT N'  (msdb 접근 불가: ' + @Msg + N')';
			END CATCH
		END

		/*==========================================================================================
		  [E] SQL Agent Job 최근 실행 - 실패한 Job (인덱스 유지보수/통계 갱신 실패 등) 이 원인인 경우가 많다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'E') = 1
		BEGIN
			PRINT N'=== [E] Agent Job 최근 실행 ===';
			BEGIN TRY
				;WITH last_run AS (
					SELECT	jh.job_id,
							run_time = MAX(msdb.dbo.agent_datetime(jh.run_date, jh.run_time))
					FROM	msdb.dbo.sysjobhistory AS jh
					WHERE	jh.step_id = 0
					GROUP BY jh.job_id
				)
				SELECT	[section]			= N'E',
						job_name			= j.name,
						j.enabled,
						category			= c.name,
						last_run			= lr.run_time,
						last_age_hr			= DATEDIFF(HOUR, lr.run_time, GETDATE()),
						-- last_run_outcome 은 sysjobactivity 가 아니라 sysjobservers 에 있다
						last_outcome		= CASE js.last_run_outcome
												  WHEN 0 THEN N'실패' WHEN 1 THEN N'성공'
												  WHEN 3 THEN N'취소' WHEN 5 THEN N'미확인' END,
						last_message		= SUBSTRING(js.last_outcome_message, 1, 300),
						currently_running	= CASE WHEN ja.start_execution_date IS NOT NULL
												   AND ja.stop_execution_date IS NULL THEN 1 ELSE 0 END,
						running_min			= CASE WHEN ja.start_execution_date IS NOT NULL AND ja.stop_execution_date IS NULL
												   THEN DATEDIFF(MINUTE, ja.start_execution_date, GETDATE()) END,
						next_run			= ja.next_scheduled_run_date,
						verdict				= CASE WHEN js.last_run_outcome = 0 THEN N'!! 마지막 실행 실패 → [D1]'
												   WHEN j.enabled = 0          THEN N'비활성'
												   ELSE N'OK' END
				FROM	msdb.dbo.sysjobs AS j
				LEFT JOIN msdb.dbo.syscategories AS c ON c.category_id = j.category_id
				LEFT JOIN last_run AS lr ON lr.job_id = j.job_id
				LEFT JOIN msdb.dbo.sysjobservers AS js ON js.job_id = j.job_id
				OUTER APPLY (
					SELECT TOP (1) a.start_execution_date, a.stop_execution_date, a.next_scheduled_run_date
					FROM	msdb.dbo.sysjobactivity AS a
					WHERE	a.job_id = j.job_id
					ORDER BY a.session_id DESC
				) AS ja
				ORDER BY CASE WHEN js.last_run_outcome = 0 THEN 0 ELSE 1 END, j.name;
			END TRY
			BEGIN CATCH
				SET @Msg = ERROR_MESSAGE();
				PRINT N'  (msdb 접근 불가: ' + @Msg + N')';
			END CATCH
		END

		/*==========================================================================================
		  [F] 가용성 그룹 / 복제 / CDC - 보조 복제본 지연은 주 복제본의 로그 재사용을 막아 디스크를 채운다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'F') = 1
		BEGIN
			PRINT N'=== [F] 가용성 그룹 상태 ===';
			IF CAST(SERVERPROPERTY('IsHadrEnabled') AS INT) = 1
				SELECT	[section]			= N'F',
						ag_name				= ag.name,
						replica_server		= ar.replica_server_name,
						ars.role_desc,
						ars.connected_state_desc,
						ars.synchronization_health_desc,
						ar.availability_mode_desc,
						ar.failover_mode_desc,
						db_name				= DB_NAME(drs.database_id),
						drs.synchronization_state_desc,
						drs.is_suspended,
						drs.suspend_reason_desc,
						log_send_queue_kb	= drs.log_send_queue_size,
						redo_queue_kb		= drs.redo_queue_size,
						drs.last_commit_time,
						commit_lag_sec		= DATEDIFF(SECOND, drs.last_commit_time, GETDATE())
				FROM	sys.availability_groups AS ag
				JOIN	sys.availability_replicas AS ar ON ar.group_id = ag.group_id
				JOIN	sys.dm_hadr_availability_replica_states AS ars ON ars.replica_id = ar.replica_id
				LEFT JOIN sys.dm_hadr_database_replica_states AS drs ON drs.replica_id = ar.replica_id
				ORDER BY ag.name, ar.replica_server_name, DB_NAME(drs.database_id);
			ELSE
				PRINT N'  (가용성 그룹 미구성)';

			PRINT N'--- [F-2] 복제 / CDC 활성 DB ---';
			SELECT	[section]	= N'F-2',
					db_name		= d.name, d.is_published, d.is_subscribed, d.is_merge_published,
					d.is_distributor, d.is_cdc_enabled, d.log_reuse_wait_desc
			FROM	sys.databases AS d
			WHERE	d.is_published = 1 OR d.is_subscribed = 1 OR d.is_merge_published = 1
			OR		d.is_distributor = 1 OR d.is_cdc_enabled = 1;
		END

		/*==========================================================================================
		  [G][D3] 에러로그 - 현재 로그를 한 번만 읽어 두 섹션이 함께 쓴다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'G') = 1 OR dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
		BEGIN
			CREATE TABLE #errlog (LogDate DATETIME, ProcessInfo NVARCHAR(100), [Text] NVARCHAR(MAX));
			BEGIN TRY
				INSERT INTO #errlog
				EXEC sys.xp_readerrorlog 0, 1, NULL, NULL, NULL, NULL, N'DESC';
			END TRY
			BEGIN CATCH
				SET @Msg = ERROR_MESSAGE();
				PRINT N'  (에러로그 조회 불가 - 권한 필요: ' + @Msg + N')';
			END CATCH

			IF dbo.ufnPerfSectionEnabled(@Section, N'G') = 1
			BEGIN
				-- 백업 실패 / I/O 지연 경고 / 스케줄러 hang / 메모리 부족이 여기 먼저 남는다
				PRINT N'=== [G] 에러로그 최근 오류 (최근 24시간) ===';
				SELECT TOP (60)
						[section]	= N'G',
						e.LogDate, e.ProcessInfo,
						message		= SUBSTRING(e.[Text], 1, 500)
				FROM	#errlog AS e
				WHERE	e.LogDate > DATEADD(HOUR, -24, GETDATE())
				AND		(e.[Text] LIKE N'%error%'       OR e.[Text] LIKE N'%fail%'
					  OR e.[Text] LIKE N'%cannot%'      OR e.[Text] LIKE N'%corrupt%'
					  OR e.[Text] LIKE N'%I/O requests taking longer%'
					  OR e.[Text] LIKE N'%appears to be non-yielding%'
					  OR e.[Text] LIKE N'%insufficient%'
					  OR e.[Text] LIKE N'%deadlock%'    OR e.[Text] LIKE N'%timeout%'
					  OR e.[Text] LIKE N'%오류%'        OR e.[Text] LIKE N'%실패%')
				ORDER BY e.LogDate DESC;
			END

			IF dbo.ufnPerfSectionEnabled(@Section, N'D3') = 1
			BEGIN
				-- "I/O requests taking longer than 15 seconds" 가 보이면 스토리지 문제 (uspPerfIo 와 대조)
				PRINT N'=== [D3] DRILL: 에러로그 성능 경고 (최근 7일) ===';
				SELECT	[section]	= N'D3',
						e.LogDate, e.ProcessInfo,
						kind		= CASE WHEN e.[Text] LIKE N'%I/O requests taking longer%' THEN N'I/O 지연'
										   WHEN e.[Text] LIKE N'%non-yielding%'               THEN N'스케줄러 hang'
										   WHEN e.[Text] LIKE N'%memory%'                     THEN N'메모리'
										   WHEN e.[Text] LIKE N'%latch%'                      THEN N'래치'
										   WHEN e.[Text] LIKE N'%autogrow%' OR e.[Text] LIKE N'%자동 증가%' THEN N'파일 자동증가'
										   ELSE N'기타' END,
						message		= SUBSTRING(e.[Text], 1, 600)
				FROM	#errlog AS e
				WHERE	e.LogDate > DATEADD(DAY, -7, GETDATE())
				AND		(e.[Text] LIKE N'%I/O requests taking longer%'
					  OR e.[Text] LIKE N'%non-yielding%'
					  OR e.[Text] LIKE N'%A significant part of sql server process memory has been paged out%'
					  OR e.[Text] LIKE N'%Buffer latch timeout%'
					  OR e.[Text] LIKE N'%autogrow%')
				ORDER BY e.LogDate DESC;
			END

			DROP TABLE #errlog;
		END

		/*==========================================================================================
		  [D1] 실패한 Job 의 단계별 상세 (최근 3일)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D1') = 1
		BEGIN
			PRINT N'=== [D1] DRILL: 최근 실패한 Job 단계 (최근 3일) ===';
			BEGIN TRY
				SELECT TOP (50)
						[section]		= N'D1',
						job_name		= j.name,
						jh.step_id,
						jh.step_name,
						run_time		= msdb.dbo.agent_datetime(jh.run_date, jh.run_time),
						duration_sec	= (jh.run_duration / 10000) * 3600
										+ ((jh.run_duration / 100) % 100) * 60
										+ (jh.run_duration % 100),
						outcome			= CASE jh.run_status WHEN 0 THEN N'실패' WHEN 1 THEN N'성공'
															 WHEN 2 THEN N'재시도' WHEN 3 THEN N'취소' END,
						jh.sql_severity,
						jh.sql_message_id,
						message			= SUBSTRING(jh.message, 1, 800)
				FROM	msdb.dbo.sysjobhistory AS jh
				JOIN	msdb.dbo.sysjobs AS j ON j.job_id = jh.job_id
				WHERE	jh.run_status IN (0, 2, 3)
				AND		jh.run_date >= CAST(CONVERT(CHAR(8), DATEADD(DAY, -3, GETDATE()), 112) AS INT)
				ORDER BY jh.run_date DESC, jh.run_time DESC;
			END TRY
			BEGIN CATCH
				SET @Msg = ERROR_MESSAGE();
				PRINT N'  (msdb 접근 불가: ' + @Msg + N')';
			END CATCH
		END

		/*==========================================================================================
		  [D2] 백업 소요시간 추이 - 백업 창이 길어지면 피크와 겹쳐 I/O 를 잡아먹는다 (uspPerfIo BACKUPIO)
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D2') = 1
		BEGIN
			PRINT N'=== [D2] DRILL: 최근 백업 소요시간 (' + @DatabaseName + N', 30건) ===';
			BEGIN TRY
				SELECT TOP (30)
						[section]			= N'D2',
						bs.database_name,
						backup_type			= CASE bs.type WHEN 'D' THEN N'FULL' WHEN 'I' THEN N'DIFF'
														   WHEN 'L' THEN N'LOG'  ELSE bs.type END,
						bs.backup_start_date,
						bs.backup_finish_date,
						duration_sec		= DATEDIFF(SECOND, bs.backup_start_date, bs.backup_finish_date),
						size_mb				= CAST(bs.backup_size / 1048576.0 AS DECIMAL(12,2)),
						compressed_mb		= CAST(bs.compressed_backup_size / 1048576.0 AS DECIMAL(12,2)),
						throughput_mb_sec	= CAST(bs.backup_size / 1048576.0
												   / NULLIF(DATEDIFF(SECOND, bs.backup_start_date, bs.backup_finish_date), 0) AS DECIMAL(12,2)),
						device				= (SELECT TOP (1) mf.physical_device_name
											   FROM msdb.dbo.backupmediafamily AS mf
											   WHERE mf.media_set_id = bs.media_set_id)
				FROM	msdb.dbo.backupset AS bs
				WHERE	bs.database_name = @DatabaseName
				ORDER BY bs.backup_finish_date DESC;
			END TRY
			BEGIN CATCH
				SET @Msg = ERROR_MESSAGE();
				PRINT N'  (msdb 접근 불가: ' + @Msg + N')';
			END CATCH
		END

		/*==========================================================================================
		  [D4] 파일 크기 대비 증가 여력 - max_size 에 가까우면 곧 멈춘다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D4') = 1
		BEGIN
			PRINT N'=== [D4] DRILL: 파일 증가 여력 ===';
			SELECT	[section]		= N'D4',
					db_name			= DB_NAME(mf.database_id),
					mf.name,
					mf.type_desc,
					size_gb			= CAST(mf.size / 128.0 / 1024 AS DECIMAL(12,2)),
					max_size		= CASE mf.max_size WHEN -1 THEN N'UNLIMITED'
													   WHEN 268435456 THEN N'LOG 2TB'
													   ELSE CAST(CAST(mf.max_size / 128.0 / 1024 AS DECIMAL(12,2)) AS NVARCHAR(20)) + N' GB' END,
					used_pct_of_max	= CASE WHEN mf.max_size > 0 THEN CAST(100.0 * mf.size / mf.max_size AS DECIMAL(5,1)) END,
					volume_free_gb	= CAST(vs.available_bytes / 1073741824.0 AS DECIMAL(12,1)),
					verdict			= CASE WHEN mf.max_size > 0 AND 100.0 * mf.size / mf.max_size > 90 THEN N'!! max_size 90% 초과'
										   WHEN vs.available_bytes < 10737418240                         THEN N'!! 볼륨 여유 10GB 미만'
										   ELSE N'OK' END
			FROM	sys.master_files AS mf
			CROSS APPLY sys.dm_os_volume_stats(mf.database_id, mf.file_id) AS vs
			ORDER BY CASE WHEN mf.max_size > 0 THEN 100.0 * mf.size / mf.max_size ELSE 0 END DESC,
					 vs.available_bytes;
		END

		/*==========================================================================================
		  [D5] 실행 중인 관리 명령 - 백업/복원/DBCC/인덱스 작업. 범인이 사용자 쿼리가 아닌 경우가 흔하다
		==========================================================================================*/
		IF dbo.ufnPerfSectionEnabled(@Section, N'D5') = 1
		BEGIN
			PRINT N'=== [D5] DRILL: 실행 중인 관리 명령 ===';
			SELECT	[section]		= N'D5',
					r.session_id,
					r.command,
					pct_complete	= CAST(r.percent_complete AS DECIMAL(5,2)),
					elapsed_min		= r.total_elapsed_time / 60000,
					est_remain_min	= r.estimated_completion_time / 60000,
					r.status, r.wait_type, r.blocking_session_id,
					db_name			= DB_NAME(r.database_id),
					host			= s.host_name,
					program			= s.program_name,
					login			= s.login_name,
					stmt			= SUBSTRING(st.text, 1, 500)
			FROM	sys.dm_exec_requests AS r
			LEFT JOIN sys.dm_exec_sessions AS s ON s.session_id = r.session_id
			OUTER APPLY sys.dm_exec_sql_text(r.sql_handle) AS st
			WHERE	r.session_id <> @@SPID
			AND		(r.command IN (N'BACKUP DATABASE', N'BACKUP LOG', N'RESTORE DATABASE', N'RESTORE LOG',
								   N'DBCC', N'DbccFilesCompact', N'DbccSpaceReclaim', N'ALTER INDEX',
								   N'KILLED/ROLLBACK', N'SHRINKDATABASE', N'SHRINKFILE',
								   N'UPDATE STATISTICS', N'CREATE INDEX')
					 OR r.percent_complete > 0)
			ORDER BY r.total_elapsed_time DESC;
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
EXEC dbo.uspPerfHealth N'AdventureWorks2017'
EXEC dbo.uspPerfHealth N'AdventureWorks2017', N'DRILL'
*/
