CREATE PROCEDURE [dbo].[uspCheckSchemaWithModelFolder]
	@SourceDirectoryName	NVARCHAR(MAX),	--	= 'SOURCE',
	@TargetDirectoryName	NVARCHAR(MAX),	--	= 'TARGET',
	@PathOfTwoDirectories	NVARCHAR(MAX),	--	= 'D:\Work', 
	@CatalogList			dbo.UT_CATALOG	READONLY,
	@DEBUG					BIT				= 0
AS 
BEGIN 

	SET NOCOUNT, XACT_ABORT ON; 

	DECLARE @CatalogsToCheck dbo.UT_CATALOG

	DECLARE @CatalogsInDB dbo.UT_CATALOG

	BEGIN TRY

		--Catalogs in DB 
		INSERT INTO @CatalogsInDB (catalog_name)
		SELECT CAST(name AS NVARCHAR(MAX)) FROM master.sys.databases WHERE database_id > 4	-- master, tempdb, model, msdb 등 시스템 DB 제외

		-- Candidate 
		INSERT INTO @CatalogsToCheck (catalog_name)
		SELECT CAST(catalog_name AS NVARCHAR(MAX)) FROM @CatalogList

		IF NOT EXISTS (SELECT 1 FROM @CatalogsToCheck)
		BEGIN
			INSERT INTO @CatalogsToCheck (catalog_name)
			SELECT catalog_name FROM @CatalogsInDB
		END


		DECLARE @IDX INT = 1
		DECLARE @CatalogName NVARCHAR(MAX) 
		DECLARE @SCHEMA_SOURCE XML(dbo.xsd_Schema) = NULL 
		DECLARE @SCHEMA_TARGET XML(dbo.xsd_Schema) = NULL 
		DECLARE	@FilePath_SOURCE NVARCHAR(MAX) = @PathOfTwoDirectories + '\' + @SourceDirectoryName
		DECLARE @FilePath_TARGET NVARCHAR(MAX) = @PathOfTwoDirectories + '\' + @TargetDirectoryName 
		DECLARE @FileName NVARCHAR(MAX) = ''
		DECLARE @MissMatchedCount INT = 0 
		DECLARE @MissMatchedlist TABLE ( 
			CatalogName			NVARCHAR(MAX) , 
			MissMatchedCount	INT
		)

		WHILE (@IDX <= (SELECT COUNT(*) FROM @CatalogsToCheck)) 
		BEGIN 
			SET @CatalogName = (SELECT catalog_name FROM @CatalogsToCheck WHERE IDX = @IDX) 
			SET @FileName	= @CatalogName + '.xml' 
			SET @SCHEMA_SOURCE = NULL 
			SET @SCHEMA_TARGET = NULL 
			SET @MissMatchedCount = 0 
	
	
			IF (@DEBUG = 1)
				PRINT('@CatalogName: ' + @CatalogName + ' @FileName: ' + @FileName + '@IDX: ' + CAST(@IDX AS NVARCHAR( MAX) ) )
		

			-- 파일이 없거나 읽을 수 없는 DB 는 NULL 로 표시하고 다음 DB 로 넘어간다 (원인은 uspGetXmlFromFile 이 LogError 에 남긴다)
			BEGIN TRY
				-- SOURCE DB 
				EXEC dbo.uspGetXmlFromFile 
					@FileName, 
					@FilePath_SOURCE, 
					@SCHEMA_SOURCE OUTPUT 
	
				-- TARGET DB 
				EXEC dbo.uspGetXmlFromFile
					@FileName, 
					@FilePath_TARGET, 
					@SCHEMA_TARGET OUTPUT 
			END TRY
			BEGIN CATCH
				PRINT(N'비교하지 못함: ' + @CatalogName)
			END CATCH

			IF (@DEBUG = 1 ) 
				SELECT @CatalogName AS CatalogName, 
					@SCHEMA_SOURCE AS SchemaSourceFromFile, 
					@SCHEMA_TARGET AS SchemaTargetFromFile 

			--SELECT @CatalogName AS 'DB_NAME' 
			IF @SCHEMA_SOURCE IS NOT NULL AND @SCHEMA_TARGET IS NOT NULL
			BEGIN
				EXEC @MissMatchedCount = dbo.uspCheckSchemaEqualityByXML 
											@SCHEMA_SOURCE , 
											@SCHEMA_TARGET 
			END 
			ELSE 
			BEGIN 
				SET @MissMatchedCount = NULL 
			END 

			INSERT INTO @MissMatchedlist VALUES (@CatalogName, @MissMatchedCount)

			IF (@DEBUG = 1) 
				SELECT 
					@SCHEMA_SOURCE AS SchemaSource, 
					@SCHEMA_TARGET AS SchemaTarget, 
					@MissMatchedCount AS MissMatchedCount 
				
			SET @IDX = @IDX + 1	
		END 

		-- Catalog 별 불일치 갯수 출력 (NULL = 파일을 읽지 못해 비교하지 않음)
		SELECT	CatalogName, MissMatchedCount 
		FROM	@MissMatchedlist 
		--WHERE MissMatchedCount > 0 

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
	END CATCH
END
GO

/* TEST CODE
DECLARE
	@SourceDirectoryName	NVARCHAR(MAX)	= 'Schema_Test',
	@TargetDirectoryName	NVARCHAR(MAX)	= 'Schema_Test2',
	@PathOfTwoDirectories	NVARCHAR(MAX)	= 'D:', 
	@CatalogList			dbo.UT_CATALOG,
	@DEBUG					BIT				= 1

EXEC [dbo].[uspCheckSchemaWithModelFolder]
	@SourceDirectoryName,
	@TargetDirectoryName,
	@PathOfTwoDirectories, 
	@CatalogList,
	@DEBUG	
*/