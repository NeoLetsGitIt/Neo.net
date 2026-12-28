-- [Maintenance] 백업 이력으로 다른 이름의 DB 에 복원 (특정 시점 복원)
--   msdb 의 백업 이력에서 FULL → DIFF → LOG 순서를 찾아 복원 명령을 만든다. 기본(@Execute = 0)은 스크립트만 돌려준다.
--     @StopAt = NULL : 마지막 백업까지        @StopAt = '2026-01-02 03:04:05' : 그 시점까지 (그 시점 뒤에 받은 로그 백업이 있어야 함)
--   ★ 원본을 덮어쓰지 않는다. @TargetDatabase 가 이미 있으면 거절한다. 원본을 되돌리려면 복원된 DB 를 확인한 뒤 직접 이름을 바꾼다.
--   사고 직후라면 먼저 비상 로그 백업을 받을 것: BACKUP LOG [DB] TO DISK = '...' WITH NORECOVERY  (원본이 RESTORING 상태가 된다)
--   로그 체인이 중간에 끊겼거나, 디스크 여유가 모자라면 오류로 끝나고 아무것도 복원하지 않는다.
--   디스크 / URL 백업만 다룬다. 스냅숏 · 가상 장치(다른 백업 도구)로 받은 백업은 쓰지 않는다.
--   백업 이력은 이 서버의 msdb 기준이다 (다른 서버에서 받은 백업, 정리된 이력은 찾지 못한다).
CREATE PROCEDURE [dbo].[uspMaintRestore]
	@DatabaseName		SYSNAME,						-- 원본 DB 이름 (지워진 DB 도 백업 이력이 있으면 가능)
	@TargetDatabase		SYSNAME			= NULL,			-- NULL = {원본}_restore
	@StopAt				DATETIME2(0)	= NULL,
	@DataDirectory		NVARCHAR(1024)	= NULL,			-- NULL = 인스턴스 기본 데이터 경로
	@LogDirectory		NVARCHAR(1024)	= NULL,			-- NULL = 인스턴스 기본 로그 경로
	@CheckDb			BIT				= 0,			-- 1 = 복원한 뒤 DBCC CHECKDB
	@DropAfter			BIT				= 0,			-- 1 = 끝나면(실패해도) 복원한 DB 를 지운다 (복원 테스트용)
	@Execute			BIT				= 0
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

	DECLARE @StartTime DATETIME2(3) = SYSDATETIME();

	SET @TargetDatabase = ISNULL(@TargetDatabase, LEFT(@DatabaseName, 120) + N'_restore');
	SET @DataDirectory = ISNULL(@DataDirectory, CONVERT(NVARCHAR(1024), SERVERPROPERTY('InstanceDefaultDataPath')));
	SET @LogDirectory  = ISNULL(@LogDirectory,  CONVERT(NVARCHAR(1024), SERVERPROPERTY('InstanceDefaultLogPath')));
	-- 끝에 구분자를 하나만 둔다 (Linux 경로는 /)
	IF RIGHT(@DataDirectory, 1) NOT IN (N'\', N'/')	SET @DataDirectory += IIF(LEFT(@DataDirectory, 1) = N'/', N'/', N'\');
	IF RIGHT(@LogDirectory, 1)  NOT IN (N'\', N'/')	SET @LogDirectory  += IIF(LEFT(@LogDirectory, 1)  = N'/', N'/', N'\');

	IF @DatabaseName IS NULL OR @DatabaseName IN (N'master', N'model', N'msdb', N'tempdb') OR ISNULL(@DataDirectory, N'') = N'' OR ISNULL(@LogDirectory, N'') = N''
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. 사용자 DB 이름과 데이터 / 로그 경로가 필요합니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF DB_ID(@TargetDatabase) IS NOT NULL
	BEGIN
		RAISERROR(N'대상 DB 가 이미 있습니다: %s. 덮어쓰지 않습니다. 다른 @TargetDatabase 를 지정하세요.', 16, 1, @TargetDatabase);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF @Execute = 1 AND @@TRANCOUNT > 0
	BEGIN
		RAISERROR(N'트랜잭션 안에서는 실행할 수 없습니다.', 16, 1);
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

		DECLARE	@SetId		INT,
				@SetGuid	UNIQUEIDENTIFIER,
				@Family		UNIQUEIDENTIFIER,
				@Fork		UNIQUEIDENTIFIER,
				@Lsn		NUMERIC(25,0),
				@Covered	DATETIME,			-- 여기까지는 확실히 복원된다
				@Next		INT,
				@Text		NVARCHAR(400);

		-- 1. 쓸 수 있는 백업만 (파일이 디스크 / URL 이고, NUL 로 버린 것 · 스냅숏 · 손상 · 다른 서버 것이 아닌 것)
		CREATE TABLE #set
		(
			backup_set_id INT PRIMARY KEY, type CHAR(1) COLLATE DATABASE_DEFAULT, media_set_id INT, position INT, backup_set_uuid UNIQUEIDENTIFIER, base_guid UNIQUEIDENTIFIER, family_guid UNIQUEIDENTIFIER,
			first_fork UNIQUEIDENTIFIER, last_fork UNIQUEIDENTIFIER, first_lsn NUMERIC(25,0), last_lsn NUMERIC(25,0), start_date DATETIME, finish_date DATETIME, has_checksum BIT
		);
		INSERT	#set
		SELECT	bs.backup_set_id, bs.type, bs.media_set_id, bs.position, bs.backup_set_uuid, bs.differential_base_guid, bs.family_guid,
				bs.first_recovery_fork_guid, bs.last_recovery_fork_guid, bs.first_lsn, bs.last_lsn, bs.backup_start_date, bs.backup_finish_date, bs.has_backup_checksums
		FROM	msdb.dbo.backupset AS bs
		WHERE	bs.database_name COLLATE DATABASE_DEFAULT = @DatabaseName
		AND		bs.server_name COLLATE DATABASE_DEFAULT = CONVERT(SYSNAME, SERVERPROPERTY('ServerName')) COLLATE DATABASE_DEFAULT
		AND		bs.type IN ('D', 'I', 'L')
		AND		bs.is_snapshot = 0
		AND		bs.is_damaged = 0
		AND		NOT EXISTS (SELECT 1 FROM msdb.dbo.backupmediafamily AS mf WHERE mf.media_set_id = bs.media_set_id AND (mf.device_type NOT IN (2, 102, 9, 109) OR UPPER(mf.physical_device_name) IN (N'NUL', N'NUL:', N'/DEV/NULL')));

		-- 2. FULL → DIFF → LOG 순서 고르기
		CREATE TABLE #chain (no INT IDENTITY(1,1) PRIMARY KEY, backup_set_id INT NOT NULL, type CHAR(1) COLLATE DATABASE_DEFAULT NOT NULL);

		SELECT TOP (1) @SetId = backup_set_id, @SetGuid = backup_set_uuid, @Family = family_guid, @Fork = last_fork, @Lsn = last_lsn, @Covered = finish_date
		FROM	#set
		WHERE	type = 'D' AND (@StopAt IS NULL OR finish_date <= @StopAt)
		ORDER BY finish_date DESC, backup_set_id DESC;
		IF @SetId IS NULL
		BEGIN
			SET @Text = ISNULL(CONVERT(NVARCHAR(19), @StopAt, 120) + N' 이전의 ', N'');
			RAISERROR(N'%s 의 %s전체 백업 이력이 없습니다 (디스크 / URL 백업만 찾습니다).', 16, 1, @DatabaseName, @Text);
		END
		INSERT #chain VALUES (@SetId, 'D');

		SET @Next = NULL;
		SELECT TOP (1) @Next = backup_set_id, @Fork = last_fork, @Lsn = last_lsn, @Covered = finish_date
		FROM	#set
		WHERE	type = 'I' AND base_guid = @SetGuid AND (@StopAt IS NULL OR finish_date <= @StopAt)
		ORDER BY finish_date DESC, backup_set_id DESC;
		IF @Next IS NOT NULL
			INSERT #chain VALUES (@Next, 'I');

		WHILE @StopAt IS NULL OR @Covered < @StopAt
		BEGIN
			SET @Next = NULL;
			SELECT TOP (1) @Next = backup_set_id, @Fork = last_fork, @Lsn = last_lsn, @Covered = start_date
			FROM	#set
			WHERE	type = 'L' AND family_guid = @Family AND first_fork = @Fork AND first_lsn <= @Lsn AND last_lsn > @Lsn
			ORDER BY last_lsn DESC;
			IF @Next IS NULL
				BREAK;
			INSERT #chain VALUES (@Next, 'L');
		END

		SET @Text = CONVERT(NVARCHAR(19), @Covered, 120);
		IF @StopAt IS NOT NULL AND @Covered < @StopAt
			RAISERROR(N'%s 를 그 시점까지 복원할 수 없습니다. 이어지는 로그 백업으로 복원할 수 있는 마지막 시각은 %s 입니다. 로그 백업을 받은 뒤 다시 하세요.', 16, 1, @DatabaseName, @Text);

		-- 이어지지 않는 로그 백업이 뒤에 있으면 체인이 끊긴 것 (다른 도구가 로그를 가져갔거나 백업 이력이 빠짐)
		IF @StopAt IS NULL AND EXISTS (
			SELECT	1
			FROM	msdb.dbo.backupset AS bs
			WHERE	bs.database_name COLLATE DATABASE_DEFAULT = @DatabaseName
			AND		bs.family_guid = @Family
			AND		bs.type = 'L'
			AND		bs.last_lsn > @Lsn)
			RAISERROR(N'%s 의 로그 백업이 중간에 끊겼습니다. %s 까지만 복원할 수 있습니다 (그때까지 복원하려면 @StopAt 을 지정). 전체 백업을 새로 받으세요.', 16, 1, @DatabaseName, @Text);

		-- 3. 파일 옮길 위치. 백업 도중에 추가된 파일은 그 파일이 처음 나오는 백업에서 MOVE 한다
		CREATE TABLE #file (logical_name SYSNAME COLLATE DATABASE_DEFAULT PRIMARY KEY, no INT, is_log BIT, size_bytes NUMERIC(20,0), target NVARCHAR(2000) COLLATE DATABASE_DEFAULT);
		INSERT	#file
		SELECT	x.logical_name, x.no, IIF(x.file_type = 'L', 1, 0), x.size_bytes,
				IIF(x.file_type = 'L', @LogDirectory, @DataDirectory) + n.name + CASE x.file_type WHEN 'L' THEN N'.ldf' WHEN 'S' THEN N'' ELSE N'.ndf' END
		FROM	(
					SELECT	logical_name = f.logical_name COLLATE DATABASE_DEFAULT, f.file_type, c.no,
							size_bytes	= MAX(f.file_size) OVER (PARTITION BY f.logical_name),
							rn			= ROW_NUMBER() OVER (PARTITION BY f.logical_name ORDER BY c.no)
					FROM	#chain AS c
					JOIN	msdb.dbo.backupfile AS f ON f.backup_set_id = c.backup_set_id
					WHERE	f.state <> 8
				) AS x
		CROSS APPLY (SELECT name = REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(@TargetDatabase + N'_' + x.logical_name,
							N'\', N'_'), N'/', N'_'), N':', N'_'), N'*', N'_'), N'?', N'_'), N'"', N'_'), N'<', N'_'), N'>', N'_'), N'|', N'_')) AS n
		WHERE	x.rn = 1;

		-- 4. 디스크 여유. 이 인스턴스의 DB 파일이 있는 볼륨만 알 수 있다 (모르면 확인하지 않고 detail 에 적는다)
		DECLARE @SpaceNote NVARCHAR(400) = N'디스크 여유 확인함';
		CREATE TABLE #volume (volume NVARCHAR(400) COLLATE DATABASE_DEFAULT PRIMARY KEY, free_bytes BIGINT);
		INSERT	#volume
		SELECT	vs.volume_mount_point, MIN(vs.available_bytes)
		FROM	sys.master_files AS mf
		CROSS APPLY sys.dm_os_volume_stats(mf.database_id, mf.file_id) AS vs
		WHERE	vs.volume_mount_point IS NOT NULL
		GROUP BY vs.volume_mount_point;

		SET @Text = NULL;
		SELECT	@Text = ISNULL(@Text + N', ', N'') + ISNULL(x.volume, N'?') + N' 필요 ' + CONVERT(NVARCHAR(30), CAST(x.need / 1073741824.0 AS DECIMAL(18,1)))
						+ N' GB / 여유 ' + ISNULL(CONVERT(NVARCHAR(30), CAST(x.free_bytes / 1073741824.0 AS DECIMAL(18,1))) + N' GB', N'모름'),
				@SpaceNote = IIF(x.volume IS NULL, N'디스크 여유를 확인하지 못함', @SpaceNote)
		FROM	(
					SELECT	v.volume, free_bytes = MIN(v.free_bytes), need = SUM(f.size_bytes)
					FROM	#file AS f
					OUTER APPLY (SELECT TOP (1) volume, free_bytes FROM #volume WHERE LEFT(f.target, LEN(volume)) = volume ORDER BY LEN(volume) DESC) AS v
					GROUP BY v.volume
				) AS x
		WHERE	x.volume IS NULL OR x.need * 1.05 > x.free_bytes;
		IF @Text IS NOT NULL AND @SpaceNote = N'디스크 여유 확인함'
			RAISERROR(N'복원할 공간이 모자랍니다: %s', 16, 1, @Text);

		-- 5. 명령
		DECLARE	@T			NVARCHAR(300) = QUOTENAME(@TargetDatabase),
				@Lit		NVARCHAR(300) = N'N''' + REPLACE(@TargetDatabase, N'''', N'''''') + N'''',
				@Seq		INT,
				@LastNo		INT = (SELECT MAX(no) FROM #chain),
				@No			INT = 1;

		WHILE @No <= @LastNo
		BEGIN
			INSERT	#MaintQueue (DatabaseName, ObjectName, Action, Detail, Command, DependsOn)
			SELECT	N'master', @TargetDatabase,
					CASE c.type WHEN 'D' THEN 'RESTORE_FULL' WHEN 'I' THEN 'RESTORE_DIFF' ELSE 'RESTORE_LOG' END,
					N'백업 시작 ' + CONVERT(NVARCHAR(19), s.start_date, 120) + IIF(@No = 1, N' / ' + @SpaceNote, N''),
					IIF(c.type = 'L', N'RESTORE LOG ', N'RESTORE DATABASE ') + @T + N' FROM '
					+ STUFF((SELECT	N', ' + IIF(mf.device_type IN (9, 109), N'URL', N'DISK') + N' = N''' + REPLACE(mf.physical_device_name, N'''', N'''''') + N''''
							 FROM	msdb.dbo.backupmediafamily AS mf
							 WHERE	mf.media_set_id = s.media_set_id AND mf.mirror = 0
							 ORDER BY mf.family_sequence_number
							 FOR XML PATH(''), TYPE).value('.', 'NVARCHAR(MAX)'), 1, 2, N'')
					+ N' WITH FILE = ' + CONVERT(NVARCHAR(10), s.position)
					+ ISNULL((SELECT N', MOVE N''' + REPLACE(f.logical_name, N'''', N'''''') + N''' TO N'''
									+ REPLACE(IIF(f.is_log = 0 AND f.logical_name = p.logical_name, LEFT(f.target, LEN(f.target) - 4) + N'.mdf', f.target), N'''', N'''''') + N''''
							  FROM	#file AS f
							  OUTER APPLY (SELECT TOP (1) logical_name = bf.logical_name COLLATE DATABASE_DEFAULT FROM msdb.dbo.backupfile AS bf
										   WHERE bf.backup_set_id = s.backup_set_id AND bf.file_number = 1) AS p
							  WHERE	f.no = @No
							  FOR XML PATH(''), TYPE).value('.', 'NVARCHAR(MAX)'), N'')
					+ IIF(s.has_checksum = 1, N', CHECKSUM', N'')
					+ IIF(c.type = 'L' AND @StopAt IS NOT NULL, N', STOPAT = N''' + CONVERT(NVARCHAR(19), @StopAt, 126) + N'''', N'')
					+ N', NORECOVERY;',
					@Seq
			FROM	#chain AS c
			JOIN	#set AS s ON s.backup_set_id = c.backup_set_id
			WHERE	c.no = @No;
			SELECT @Seq = SCOPE_IDENTITY(), @No += 1;
		END

		INSERT #MaintQueue (DatabaseName, ObjectName, Action, Detail, Command, DependsOn)
		VALUES (N'master', @TargetDatabase, 'RECOVER',
				N'복원 시점 ' + IIF(@StopAt IS NULL, N'마지막 백업 (' + CONVERT(NVARCHAR(19), @Covered, 120) + N' 이후)', CONVERT(NVARCHAR(19), @StopAt, 120)),
				N'RESTORE DATABASE ' + @T + N' WITH RECOVERY;', @Seq);
		SET @Seq = SCOPE_IDENTITY();

		IF @CheckDb = 1
			INSERT #MaintQueue (DatabaseName, ObjectName, Action, Command, DependsOn)
			VALUES (N'master', @TargetDatabase, 'CHECKDB', N'DBCC CHECKDB(' + @Lit + N') WITH NO_INFOMSGS, ALL_ERRORMSGS;', @Seq);

		-- 앞 단계가 실패해도 지운다. 이 실행이 만든 DB 인지 만든 시각으로 한 번 더 확인한다
		IF @DropAfter = 1
			INSERT #MaintQueue (DatabaseName, ObjectName, Action, Command)
			VALUES (N'master', @TargetDatabase, 'DROP_DATABASE',
					N'IF EXISTS (SELECT 1 FROM sys.databases WHERE name = ' + @Lit + N' AND create_date >= ''' + CONVERT(NVARCHAR(19), @StartTime, 126) + N''')'
					+ N' BEGIN IF DATABASEPROPERTYEX(' + @Lit + N', ''Status'') = ''ONLINE'' ALTER DATABASE ' + @T + N' SET SINGLE_USER WITH ROLLBACK IMMEDIATE;'
					+ N' DROP DATABASE ' + @T + N'; END;');

		DECLARE @FailedCount INT, @Proc SYSNAME = OBJECT_NAME(@@PROCID);
		EXEC dbo.uspMaintRunQueue @Proc, @Execute, NULL, @StartTime, @FailedCount OUTPUT;

		IF @FailedCount > 0
			RAISERROR(N'%d 건이 실패했습니다. 결과셋 또는 dbo.LogMaintenance 를 확인하세요.', 16, 1, @FailedCount);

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
EXEC dbo.uspMaintRestore N'AdventureWorks2017'															-- 스크립트만
EXEC dbo.uspMaintRestore N'AdventureWorks2017', @StopAt = '2026-01-02 03:04:05', @TargetDatabase = N'AW_0304', @Execute = 1
*/
