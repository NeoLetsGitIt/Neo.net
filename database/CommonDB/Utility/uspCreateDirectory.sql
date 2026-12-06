-- [Utility] 디렉토리 생성
CREATE PROCEDURE [dbo].[uspCreateDirectory]
( 
	@FilePath	NVARCHAR(MAX)	= 'D:\Work'
) 
AS 
BEGIN
	
	SET NOCOUNT, XACT_ABORT ON;
	
	DECLARE @SUCCESS	INT = 0
	DECLARE @FAILURE	INT = 0 
	
	BEGIN TRY
		-- Create Directory
		DECLARE @FilePathSysName SYSNAME = @FilePath
		EXEC master.dbo.xp_create_subdir @FilePathSysName
		
		RETURN @SUCCESS 
	END TRY 
	BEGIN CATCH 
		RETURN @FAILURE 
	END CATCH 

END