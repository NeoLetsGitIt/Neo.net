CREATE PROCEDURE [dbo].[uspCheckSchemaEqualityBetweenTwoDirectories]
	@SourceDirectoryName	NVARCHAR(MAX)	= 'SOURCE',
	@TargetDirectoryName	NVARCHAR(MAX)	= 'TARGET',
	@PathOfTwoDirectories	NVARCHAR(MAX)	= 'D:\Work', 
	@DEBUG					BIT				= 0
AS 
BEGIN 

	SET NOCOUNT, XACT_ABORT ON;

	DECLARE @CatalogsToCheck AS TABLE (
		IDX				INT IDENTITY(1, 1),
		catalog_name	NVARCHAR(MAX)
	)
	
	DECLARE @CatalogsInDB AS TABLE ( 
		catalog_name	NVARCHAR(MAX) 
	)

	-- Candidate
	--INSERT INTO @CatalogsToCheck VALUES
	--()
	
	-- CatalogsinDB 
	INSERT INTO @CatalogsInDB 
	SELECT CAST(name AS NVARCHAR(MAX)) FROM sys.databases WHERE database_id > 4	-- master, tempdb, model, msdb 등 시스템 DB 제외

	DECLARE @IDX INT = 1 
	DECLARE @CatalogName NVARCHAR(MAX) 
	DECLARE @SCHEMA_SOURCE XML(dbo.xsd_Schema) = NULL
	DECLARE @SCHEMA_TARGET XML(dbo.xsd_Schema) = NULL
	DECLARE	@FilePath_SOURCE NVARCHAR(MAX) = @PathOfTwoDirectories + '\' + @SourceDirectoryName
	DECLARE @FilePath_TARGET NVARCHAR(MAX) = @PathOfTwoDirectories + '\' + @TargetDirectoryName

	DECLARE @FileName NVARCHAR(MAX) = ''
	DECLARE @MissMatchedCount INT = 0
	DECLARE @MissMatchedList TABLE (
		CatalogName			NVARCHAR(MAX),
		MissMatchedCount	INT
	)

	WHILE (@IDX <= (SELECT COUNT(*) FROM @CatalogsToCheck))
	BEGIN
		SET @CatalogName = (SELECT catalog_name FROM @CatalogsToCheck WHERE IDX = @IDX) 
		SET @FileName = @CatalogName + '.xml'
		SET @SCHEMA_SOURCE = NULL 
		SET @SCHEMA_TARGET = NULL 
		SET @MissMatchedCount = 0 
		
		/*
		IF (@DEBUG = 1)
			PRINT('@CatalogName: ' + @CatalogName + ' @FileName: ' + @FileName + CAST(@IDX AS NVARCHAR(MAX))) 
		*/

		-- SOURCE DB 
		EXEC dbo.uspGetXmlFromFile 
			@FileName , 
			@FilePath_SOURCE , 
			@SCHEMA_SOURCE OUTPUT 

		-- TARGET DB 
		EXEC dbo.uspGetXmlFromFile
			@FileName , 
			@FilePath_TARGET, 
			@SCHEMA_TARGET OUTPUT 

		/*
		I F ( (~DEBUG = 1 ) 
		SELECT @Ca t alogName AS Ca t alogName, 
		@SCHEMA_SOURCE AS SchemaSourceFromF i le, 
		@SCHEMA_TARGET AS SchemaTar get FromF i le 
		*/ 
		
		--SELECT @Ca talogName AS 'DB_NAME' 

		IF @SCHEMA_SOURCE IS NOT NULL AND @SCHEMA_TARGET IS NOT NULL 
		BEGIN
			EXEC @MissMatchedCount = 
				dbo.uspCheckSchemaEqualityByXML
					@SCHEMA_SOURCE,
					@SCHEMA_TARGET
		END
		ELSE 
		BEGIN 
			SET @MissMatchedCount = NULL
		END 

		INSERT INTO @MissMatchedlist VALUES (@CatalogName, @MissMatchedCount)

		IF (@DEBUG = 1)
			SELECT 
				@CatalogName AS CatalogName,
				@SCHEMA_SOURCE AS SchemaSource,
				@SCHEMA_TARGET AS SchemaTarget,
				@MissMatchedCount AS MissMatchedCount

			SET @IDX =+ 1
		END

		-- Catalog 별 불일 치 갯수 출력 
		SELECT CatalogName, MissMatchedCount 
		FROM @MissMatchedlist
		--WHERE MissMatchedCount > 0
END
GO