CREATE PROCEDURE [dbo].[uspCheckSchemaEqualityFromRootDirectory]
	@FilePath				NVARCHAR(MAX), --	= 'D:\',
	@CatalogList			dbo.UT_CATALOG	READONLY,
	@DEBUG					BIT = 0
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
		DECLARE @FileName NVARCHAR(MAX) = ''
		DECLARE @MissMatchedCount INT = 0 
		DECLARE @MissMatchedlist TABLE ( 
			CatalogName			NVARCHAR(MAX) , 
			MissMatchedCount	INT
		)

		WHILE (@IDX <= ( SELECT COUNT(*) FROM @CatalogsToCheck)) 
		BEGIN 
			SET @CatalogName = (SELECT catalog_name FROM @CatalogsToCheck WHERE IDX = @IDX) 
			SET @FileName	= @CatalogName + '.xml' 
			SET @SCHEMA_SOURCE = NULL 
			SET @MissMatchedCount = 0 
	
			IF (@DEBUG = 1)
				PRINT('@CatalogName: ' + @CatalogName + ' @FileName: ' + @FileName + ' @IDX: ' + CAST(@IDX AS NVARCHAR( MAX) ) )
		

			-- SOURCE DB 
			EXEC dbo.uspGetXmlFromFile 
				@FileName, 
				@FilePath, 
				@SCHEMA_SOURCE OUTPUT 
	
			IF (@DEBUG = 1 ) 
				SELECT @CatalogName AS CatalogName, 
					@SCHEMA_SOURCE AS SchemaSourceFromFile 

			--SELECT @CatalogName AS 'DB_NAME' 
			IF @SCHEMA_SOURCE IS NOT NULL
			BEGIN
				EXEC @MissMatchedCount = dbo.uspCheckSchemaEqualityBetweenXMLandCatalog
											@SCHEMA_SOURCE,
											@CatalogName
			END 

			INSERT INTO @MissMatchedlist VALUES (@CatalogName, @MissMatchedCount)

			IF (@DEBUG = 1) 
				SELECT 
					@CatalogName AS CatalogName, 
					@FileName AS FileName,
					@MissMatchedCount AS MissMatchedCount
		
			SET @IDX = @IDX + 1
		END 

		-- Catalog 별 불일치 갯수 출력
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
	@FilePath				NVARCHAR(MAX) = 'D:\',
	@CatalogList			dbo.UT_CATALOG,
	@DEBUG					BIT = 1
	
	EXEC [dbo].[uspCheckSchemaEqualityFromRootDirectory]
	@FilePath,
	@CatalogList,
	@DEBUG	

*/