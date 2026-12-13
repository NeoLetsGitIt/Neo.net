-- [Maintenance] 백업 (FULL / DIFF / LOG)
--   DB 별로 [MKDIR] → [BACKUP] → ([VERIFY]) 순서의 명령을 만든다. 앞 단계가 실패하면 뒤 단계는 건너뛴다.
--   파일: {@Directory}\{DB}\{DB}_{FULL|DIFF|LOG}_{yyyyMMdd_HHmmss}.{bak|trn}   (@SubDirectoryPerDb = 0 이면 DB 폴더 없음)
--   건너뛰는 경우 (사유는 detail):
--     DIFF : master, 기준 전체 백업 없음          LOG : master, SIMPLE 복구 모델, 로그 체인 없음(전체 백업 전), 읽기 전용
--     @ChangeBackupType = 1 이면 "기준 전체 백업 없음 / 로그 체인 없음" 인 경우 FULL 로 바꿔서 받는다.
--   ※ 오래된 백업 파일 삭제는 하지 않는다 (보존 정책은 저장소 쪽에서 관리). 이력 정리는 dbo.uspMaintCleanupHistory.
CREATE PROCEDURE [dbo].[uspMaintBackup]
	@Databases			NVARCHAR(MAX)	= NULL,			-- NULL = 현재 DB, 'USER_DATABASES', 'SYSTEM_DATABASES', 'Db1,-Db2'
	@BackupType			VARCHAR(4)		= 'FULL',		-- FULL / DIFF / LOG
	@Directory			NVARCHAR(1024)	= NULL,			-- NULL = 인스턴스 기본 백업 경로
	@SubDirectoryPerDb	BIT				= 1,
	@CopyOnly			BIT				= 0,			-- FULL/LOG: 백업 체인에 영향 없는 단발 백업
	@Compress			BIT				= NULL,			-- NULL = 서버 기본값, 1 = COMPRESSION, 0 = NO_COMPRESSION
	@Checksum			BIT				= 1,
	@Verify				BIT				= 0,			-- 1 = 백업 후 RESTORE VERIFYONLY
	@ChangeBackupType	BIT				= 0,			-- 1 = DIFF/LOG 를 받을 수 없으면 FULL 로
	@Execute			BIT				= 0,
	@TimeLimitMinutes	INT				= NULL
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

	DECLARE	@StartTime	DATETIME2(3) = SYSDATETIME(),
			@IsExpress	BIT = IIF(CAST(SERVERPROPERTY('EngineEdition') AS INT) = 4, 1, 0);

	SET @BackupType = UPPER(@BackupType);
	SET @Directory = ISNULL(@Directory, CONVERT(NVARCHAR(1024), SERVERPROPERTY('InstanceDefaultBackupPath')));
	SET @Directory = RTRIM(@Directory);
	WHILE RIGHT(@Directory, 1) IN (N'\', N'/') AND LEN(@Directory) > 3
		SET @Directory = LEFT(@Directory, LEN(@Directory) - 1);

	IF @BackupType NOT IN ('FULL', 'DIFF', 'LOG') OR ISNULL(@Directory, N'') = N''
	BEGIN
		RAISERROR(N'인자가 잘못되었습니다. BackupType = FULL/DIFF/LOG, @Directory 필요 (기본 백업 경로를 알 수 없음)', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	IF @Execute = 1 AND @@TRANCOUNT > 0
	BEGIN
		RAISERROR(N'트랜잭션 안에서는 실행할 수 없습니다.', 16, 1);
		RETURN @ERROR_INVALID_PARAM;
	END
	CREATE TABLE #db (database_name SYSNAME COLLATE DATABASE_DEFAULT, database_id INT, is_system BIT, is_read_only BIT, recovery_model NVARCHAR(60) COLLATE DATABASE_DEFAULT, is_writable BIT);
	INSERT #db EXEC dbo.uspMaintDatabaseList @Databases;
	IF NOT EXISTS (SELECT 1 FROM #db)
	BEGIN
		RAISERROR(N'대상 DB 가 없습니다: %s', 16, 1, @Databases);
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

		DECLARE	@Stamp		NVARCHAR(20) = FORMAT(@StartTime, 'yyyyMMdd_HHmmss'),
				@Db			SYSNAME,
				@DbId		INT,
				@ReadOnly	BIT,
				@Recovery	NVARCHAR(60),
				@HasBase	BIT,
				@HasChain	BIT,
				@Type		VARCHAR(4),
				@Skip		NVARCHAR(200),
				@Note		NVARCHAR(200),
				@SafeName	NVARCHAR(256),
				@Dir		NVARCHAR(1024),
				@File		NVARCHAR(2000),
				@Opt		NVARCHAR(400),
				@MkdirSeq	INT,
				@BackupSeq	INT;

		DECLARE cur CURSOR LOCAL FAST_FORWARD FOR
			SELECT	d.database_name, d.database_id, d.is_read_only, d.recovery_model,
					IIF(mf.differential_base_lsn IS NULL, 0, 1),
					IIF(rs.last_log_backup_lsn IS NULL, 0, 1)
			FROM	#db AS d
			LEFT JOIN sys.master_files AS mf ON mf.database_id = d.database_id AND mf.file_id = 1
			LEFT JOIN sys.database_recovery_status AS rs ON rs.database_id = d.database_id
			ORDER BY d.database_name;
		OPEN cur;
		FETCH NEXT FROM cur INTO @Db, @DbId, @ReadOnly, @Recovery, @HasBase, @HasChain;
		WHILE @@FETCH_STATUS = 0
		BEGIN
			SELECT @Type = @BackupType, @Skip = NULL, @Note = NULL;

			IF @Type = 'DIFF'
			BEGIN
				IF @DbId = 1								SET @Skip = N'master 는 차등 백업 불가';
				ELSE IF @HasBase = 0
				BEGIN
					IF @ChangeBackupType = 1				SELECT @Type = 'FULL', @Note = N'기준 전체 백업 없음 → FULL';
					ELSE									SET @Skip = N'기준 전체 백업 없음 (@ChangeBackupType = 1 이면 FULL)';
				END
			END
			ELSE IF @Type = 'LOG'
			BEGIN
				IF @DbId = 1								SET @Skip = N'master 는 로그 백업 불가';
				ELSE IF @Recovery = N'SIMPLE'				SET @Skip = N'SIMPLE 복구 모델';
				ELSE IF @ReadOnly = 1						SET @Skip = N'읽기 전용 DB';
				ELSE IF @HasChain = 0
				BEGIN
					IF @ChangeBackupType = 1				SELECT @Type = 'FULL', @Note = N'로그 체인 없음 → FULL';
					ELSE									SET @Skip = N'로그 체인 없음 - 전체 백업 먼저 (@ChangeBackupType = 1 이면 FULL)';
				END
			END

			IF @Skip IS NOT NULL
				INSERT #MaintQueue (DatabaseName, Action, Detail) VALUES (@Db, 'BACKUP_' + @BackupType, @Skip);
			ELSE
			BEGIN
				SET @SafeName = @Db;
				SELECT @SafeName = REPLACE(@SafeName, c, N'_')
				FROM (VALUES (N'\'), (N'/'), (N':'), (N'*'), (N'?'), (N'"'), (N'<'), (N'>'), (N'|')) AS x(c);

				SET @Dir  = @Directory + IIF(@SubDirectoryPerDb = 1, N'\' + @SafeName, N'');
				SET @File = @Dir + N'\' + @SafeName + N'_' + @Type + N'_' + @Stamp + IIF(@Type = 'LOG', N'.trn', N'.bak');

				INSERT #MaintQueue (DatabaseName, ObjectName, Action, Detail, Command)
				VALUES (@Db, @Dir, 'MKDIR', NULL,
						-- xp_create_subdir 는 실패해도 예외를 던지지 않고 반환값만 0 이 아니다
						N'DECLARE @r INT; EXEC @r = master.dbo.xp_create_subdir N''' + REPLACE(@Dir, N'''', N'''''') + N''';'
						+ N' IF @r <> 0 THROW 50000, N''백업 폴더를 만들 수 없습니다 (경로 / SQL Server 서비스 계정 권한 확인)'', 1;');
				SET @MkdirSeq = SCOPE_IDENTITY();

				SET @Opt = STUFF(
					  IIF(@Type = 'DIFF', N', DIFFERENTIAL', N'')
					+ IIF(@CopyOnly = 1 AND @Type <> 'DIFF', N', COPY_ONLY', N'')
					+ CASE WHEN @Compress = 1 AND @IsExpress = 0 THEN N', COMPRESSION'
						   WHEN @Compress = 0 THEN N', NO_COMPRESSION'
						   ELSE N'' END
					+ IIF(@Checksum = 1, N', CHECKSUM', N'')
					, 1, 2, N'');

				INSERT #MaintQueue (DatabaseName, ObjectName, Action, Detail, Command, DependsOn)
				VALUES (@Db, @File, 'BACKUP_' + @Type,
						CONCAT_WS(N' / ', @Note, @Recovery, IIF(@Compress = 1 AND @IsExpress = 1, N'Express 에디션 - 압축 생략', NULL)),
						IIF(@Type = 'LOG', N'BACKUP LOG ', N'BACKUP DATABASE ') + QUOTENAME(@Db)
						+ N' TO DISK = N''' + REPLACE(@File, N'''', N'''''') + N''''
						+ ISNULL(N' WITH ' + NULLIF(@Opt, N''), N'') + N';',
						@MkdirSeq);
				SET @BackupSeq = SCOPE_IDENTITY();

				IF @Verify = 1
					INSERT #MaintQueue (DatabaseName, ObjectName, Action, Command, DependsOn)
					VALUES (@Db, @File, 'VERIFY',
							N'RESTORE VERIFYONLY FROM DISK = N''' + REPLACE(@File, N'''', N'''''') + N''''
							+ IIF(@Checksum = 1, N' WITH CHECKSUM', N'') + N';',
							@BackupSeq);
			END

			FETCH NEXT FROM cur INTO @Db, @DbId, @ReadOnly, @Recovery, @HasBase, @HasChain;
		END
		CLOSE cur;
		DEALLOCATE cur;

		DECLARE @FailedCount INT, @Proc SYSNAME = OBJECT_NAME(@@PROCID);
		EXEC dbo.uspMaintRunQueue @Proc, @Execute, @TimeLimitMinutes, @StartTime, @FailedCount OUTPUT;

		IF @FailedCount > 0
			RAISERROR(N'%d 건이 실패했습니다. 결과셋 또는 dbo.LogMaintenance 를 확인하세요.', 16, 1, @FailedCount);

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
EXEC dbo.uspMaintBackup N'USER_DATABASES'												-- 계획만
EXEC dbo.uspMaintBackup N'USER_DATABASES', 'LOG', @ChangeBackupType = 1
EXEC dbo.uspMaintBackup N'AdventureWorks2017', 'FULL', N'D:\Backup', @CopyOnly = 1, @Compress = 1, @Verify = 1, @Execute = 1
*/
