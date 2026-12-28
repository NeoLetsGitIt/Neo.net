-- [Model] 두 폴더의 명세 XML 비교 (이 서버의 사용자 DB 전체)
--   uspCheckSchemaWithModelFolder 를 DB 목록 없이 부른다. DB 를 골라서 비교하려면 그 프로시저를 직접 부른다.
CREATE PROCEDURE [dbo].[uspCheckSchemaEqualityBetweenTwoDirectories]
	@SourceDirectoryName	NVARCHAR(MAX)	= 'SOURCE',
	@TargetDirectoryName	NVARCHAR(MAX)	= 'TARGET',
	@PathOfTwoDirectories	NVARCHAR(MAX)	= 'D:\Work', 
	@DEBUG					BIT				= 0
AS 
BEGIN 
	SET NOCOUNT, XACT_ABORT ON;

	DECLARE @AllCatalogs dbo.UT_CATALOG		-- 비어 있으면 사용자 DB 전체

	EXEC dbo.uspCheckSchemaWithModelFolder
			@SourceDirectoryName,
			@TargetDirectoryName,
			@PathOfTwoDirectories,
			@AllCatalogs,
			@DEBUG
END
GO
