-- [Transfer] 대상 DB 의 사용자 테이블 컬럼 정보 (규칙 검사 / 쿼리 생성용)
--   호출자가 #TransferColumn 을 만들어 두면 거기에 채우고, 없으면 결과셋으로 돌려준다.
--     CREATE TABLE #TransferColumn (schema_name SYSNAME COLLATE DATABASE_DEFAULT, table_name SYSNAME COLLATE DATABASE_DEFAULT,
--         column_id INT, column_name SYSNAME COLLATE DATABASE_DEFAULT, type_name SYSNAME COLLATE DATABASE_DEFAULT,
--         type_text NVARCHAR(300) COLLATE DATABASE_DEFAULT, is_nullable BIT, is_identity BIT, is_computed BIT,
--         is_rowversion BIT, is_binary BIT, is_supported BIT, pk_ordinal INT);
--   type_text : OPENJSON WITH 에 쓸 타입 (별칭 타입은 기본 타입, text/ntext/image/xml 은 (n)varchar(max)/varbinary(max)/nvarchar(max))
--   is_supported = 0 : sql_variant, CLR 타입(geography / geometry / hierarchyid / 사용자 CLR) - JSON 으로 옮길 수 없다
--   '_' 로 시작하는 테이블과 시스템 개체는 제외한다.
CREATE PROCEDURE [dbo].[uspTransferTableSchema]
	@DatabaseName	SYSNAME	= NULL,		-- NULL = 이 DB
	@SchemaName		SYSNAME	= NULL,
	@TableName		SYSNAME	= NULL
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

	SET @DatabaseName = ISNULL(@DatabaseName, DB_NAME());

	IF DATABASEPROPERTYEX(@DatabaseName, 'Status') IS NULL OR DATABASEPROPERTYEX(@DatabaseName, 'Status') <> 'ONLINE'
	BEGIN
		RAISERROR(N'온라인 상태의 데이터베이스가 아닙니다: %s', 16, 1, @DatabaseName);
		RETURN @ERROR_INVALID_PARAM;
	END

	BEGIN TRY
		CREATE TABLE #raw
		(
			schema_name		SYSNAME	COLLATE DATABASE_DEFAULT NOT NULL,
			table_name		SYSNAME	COLLATE DATABASE_DEFAULT NOT NULL,
			column_id		INT		NOT NULL,
			column_name		SYSNAME	COLLATE DATABASE_DEFAULT NOT NULL,
			type_name		SYSNAME	COLLATE DATABASE_DEFAULT NOT NULL,
			system_type_id	INT		NOT NULL,
			max_length		INT		NOT NULL,
			precision		INT		NOT NULL,
			scale			INT		NOT NULL,
			is_nullable		BIT		NOT NULL,
			is_identity		BIT		NOT NULL,
			is_computed		BIT		NOT NULL,
			pk_ordinal		INT		NULL
		);

		DECLARE @Sql NVARCHAR(MAX) = N'
		SELECT	s.name, t.name, c.column_id, c.name, ISNULL(TYPE_NAME(c.system_type_id), ISNULL(TYPE_NAME(c.user_type_id), N''?'')), c.system_type_id,
				c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, c.is_computed, pk.key_ordinal
		FROM	sys.tables AS t
		JOIN	sys.schemas AS s ON s.schema_id = t.schema_id
		JOIN	sys.columns AS c ON c.object_id = t.object_id
		OUTER APPLY (
			SELECT	ic.key_ordinal
			FROM	sys.indexes AS i
			JOIN	sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
			WHERE	i.object_id = t.object_id AND i.is_primary_key = 1 AND ic.column_id = c.column_id
		) AS pk
		WHERE	t.is_ms_shipped = 0
		AND		t.name NOT LIKE N''[_]%''
		AND		(@SchemaName IS NULL OR s.name = @SchemaName)
		AND		(@TableName IS NULL OR t.name = @TableName);';

		DECLARE @Exec NVARCHAR(400) = QUOTENAME(@DatabaseName) + N'.sys.sp_executesql';

		INSERT	#raw
		EXEC	@Exec @Sql, N'@SchemaName SYSNAME, @TableName SYSNAME', @SchemaName, @TableName;

		SELECT	schema_name, table_name, column_id, column_name, type_name,
				type_text		= CASE
									WHEN system_type_id = 35  THEN N'[varchar](MAX)'			-- text
									WHEN system_type_id = 99  THEN N'[nvarchar](MAX)'			-- ntext
									WHEN system_type_id = 34  THEN N'[varbinary](MAX)'		-- image
									WHEN system_type_id = 241 THEN N'[nvarchar](MAX)'			-- xml
									ELSE dbo.ufnFormatDataType(type_name, N'sys', 0, max_length, precision, scale)
								  END,
				is_nullable, is_identity, is_computed,
				is_rowversion	= CAST(IIF(system_type_id = 189, 1, 0) AS BIT),
				is_binary		= CAST(IIF(system_type_id IN (34, 165, 173), 1, 0) AS BIT),
				is_supported	= CAST(IIF(system_type_id IN (98, 240), 0, 1) AS BIT),
				pk_ordinal
		INTO	#col
		FROM	#raw;

		IF OBJECT_ID(N'tempdb..#TransferColumn') IS NOT NULL
			INSERT	#TransferColumn (schema_name, table_name, column_id, column_name, type_name, type_text,
					is_nullable, is_identity, is_computed, is_rowversion, is_binary, is_supported, pk_ordinal)
			SELECT	schema_name, table_name, column_id, column_name, type_name, type_text,
					is_nullable, is_identity, is_computed, is_rowversion, is_binary, is_supported, pk_ordinal
			FROM	#col;
		ELSE
			SELECT * FROM #col ORDER BY schema_name, table_name, column_id;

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
EXEC dbo.uspTransferTableSchema N'GameDB'
EXEC dbo.uspTransferTableSchema N'GameDB', N'dbo', N'Character'
*/
