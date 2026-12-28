CREATE PROCEDURE [dbo].[uspExtractSchemaAllIntoDirectory]
	@FilePath				NVARCHAR(MAX),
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

		-- Create Directory
		DECLARE @DirectoryCreated INT  = NULL
		EXEC @DirectoryCreated = dbo.uspCreateDirectory @FilePath

		IF (@DirectoryCreated <> 0)
			RAISERROR(N'폴더를 만들 수 없습니다 (경로 / SQL Server 서비스 계정 권한 확인): %s', 16, 1, @FilePath);
		ELSE
		BEGIN
			DECLARE @IDX INT = 1
			DECLARE @CatalogName NVARCHAR(MAX) 

			WHILE (@IDX <= (SELECT COUNT(*) FROM @CatalogsToCheck))
			BEGIN 
				SET @CatalogName = (SELECT catalog_name FROM @CatalogsToCheck WHERE IDX = @IDX)

				IF (@DEBUG = 1) PRINT('@CatalogName: ' + @CatalogName + ' @IDX: ' + CAST(@IDX AS NVARCHAR(MAX)))

				EXEC dbo.uspExtractSchemaIntoXMLFile
						@CatalogName, 
						@FilePath
		
				SET @IDX = @IDX + 1	
			END 
		END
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

/*	TEST CODE
DECLARE @CatalogList	dbo.UT_CATALOG

EXEC uspExtractSchemaAllIntoDirectory
		'D:\Schema_Test',
		@CatalogList
*/