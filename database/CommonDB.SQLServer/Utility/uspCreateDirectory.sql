-- [Utility] 디렉토리 생성
--   이미 있으면 그대로 두고 성공으로 본다. 반환: 0 성공, 1 실패 (원인은 xp_create_subdir 가 메시지로 알린다)
CREATE PROCEDURE [dbo].[uspCreateDirectory]
( 
	@FilePath	NVARCHAR(MAX)	= 'D:\Work'
) 
AS 
BEGIN
	
	SET NOCOUNT, XACT_ABORT ON;
	
	DECLARE @SUCCESS	INT = 0
	DECLARE @FAILURE	INT = 1 
	
	BEGIN TRY
		-- Create Directory
		-- xp_create_subdir 는 실패해도 예외를 던지지 않고 반환값만 0 이 아니다
		DECLARE @rc INT, @Path NVARCHAR(4000) = @FilePath
		EXEC @rc = master.dbo.xp_create_subdir @Path
		
		RETURN IIF(@rc = 0, @SUCCESS, @FAILURE)
	END TRY 
	BEGIN CATCH 
		RETURN @FAILURE 
	END CATCH 

END