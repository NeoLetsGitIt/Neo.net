-- [Maintenance] 대상 DB 목록 해석
--   uspMaint* 프로시저의 @Databases 인자를 해석해서 대상 DB 를 결과셋으로 돌려준다.
--     NULL                : 현재 DB
--     'USER_DATABASES'    : database_id > 4
--     'SYSTEM_DATABASES'  : master, model, msdb
--     'ALL_DATABASES'     : 전부
--     'Db1, Sales%'       : 이름 또는 LIKE 패턴
--     '-Db2', '-Test%'    : 앞에 - 를 붙이면 제외 (예: 'USER_DATABASES, -Test%')
--   tempdb, 데이터베이스 스냅샷, ONLINE 이 아닌 DB 는 항상 제외한다.
--   ※ sys.databases 를 참조하는 함수는 SSDT 빌드가 막기 때문에 프로시저로 만들었다. 호출하는 쪽은
--        CREATE TABLE #db (database_name SYSNAME, database_id INT, is_system BIT, is_read_only BIT, recovery_model NVARCHAR(60), is_writable BIT);
--        INSERT #db EXEC dbo.uspMaintDatabaseList @Databases;
CREATE PROCEDURE [dbo].[uspMaintDatabaseList]
	@Databases	NVARCHAR(MAX)	= NULL
AS
BEGIN
	SET NOCOUNT ON;

	WITH tok AS
	(
		SELECT	t = LTRIM(RTRIM(value))
		FROM	STRING_SPLIT(REPLACE(ISNULL(@Databases, DB_NAME()), N';', N','), N',')
		WHERE	LTRIM(RTRIM(value)) <> N''
	),
	inc AS (SELECT t FROM tok WHERE t NOT LIKE N'-%'),
	exc AS (SELECT t = LTRIM(SUBSTRING(t, 2, 4000)) FROM tok WHERE t LIKE N'-%')
	SELECT	database_name		= d.name COLLATE DATABASE_DEFAULT,
			d.database_id,
			is_system			= CAST(IIF(d.database_id <= 4, 1, 0) AS BIT),
			d.is_read_only,
			recovery_model		= d.recovery_model_desc COLLATE DATABASE_DEFAULT,
			is_writable			= CAST(IIF(CONVERT(NVARCHAR(20), DATABASEPROPERTYEX(d.name, 'Updateability')) = N'READ_WRITE', 1, 0) AS BIT)
	FROM	sys.databases AS d
	WHERE	d.database_id <> 2
	AND		d.source_database_id IS NULL
	AND		d.state = 0
	AND		EXISTS (SELECT 1 FROM inc
					WHERE	inc.t = N'ALL_DATABASES'
					OR		(inc.t = N'USER_DATABASES'   AND d.database_id > 4)
					OR		(inc.t = N'SYSTEM_DATABASES' AND d.database_id <= 4)
					OR		d.name COLLATE DATABASE_DEFAULT LIKE inc.t)
	AND NOT EXISTS (SELECT 1 FROM exc
					WHERE	(exc.t = N'USER_DATABASES'   AND d.database_id > 4)
					OR		(exc.t = N'SYSTEM_DATABASES' AND d.database_id <= 4)
					OR		d.name COLLATE DATABASE_DEFAULT LIKE exc.t)
	ORDER BY d.name;
END
GO

/* TEST CODE
EXEC dbo.uspMaintDatabaseList
EXEC dbo.uspMaintDatabaseList N'USER_DATABASES, -Adventure%'
EXEC dbo.uspMaintDatabaseList N'SYSTEM_DATABASES'
*/
