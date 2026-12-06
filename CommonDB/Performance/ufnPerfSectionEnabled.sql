-- [Performance] 섹션 선택 판정
--   uspPerf* 프로시저의 @Section 인자를 해석해서 해당 섹션(@Code)을 실행할지 돌려준다.
--     NULL      : 수집 섹션만 (A, B, C ... / 1, 2, 3 ...). 드릴다운(D1, D2 ...)은 제외
--     'ALL'     : 전부
--     'DRILL'   : 드릴다운(D1, D2 ...)만
--     'A,C,D2'  : 나열한 섹션만 (대소문자, 공백 무시. 구분자는 , 또는 ;)
CREATE FUNCTION [dbo].[ufnPerfSectionEnabled]
(
	@Section	NVARCHAR(200),
	@Code		NVARCHAR(10)
)
RETURNS BIT
AS
BEGIN
	DECLARE @IsDrill BIT = IIF(@Code LIKE N'D[0-9]%', 1, 0);

	IF @Section IS NULL
		RETURN IIF(@IsDrill = 1, 0, 1);

	SET @Section = UPPER(REPLACE(REPLACE(@Section, N' ', N''), N';', N','));

	IF @Section = N'ALL'
		RETURN 1;

	IF @Section = N'DRILL'
		RETURN @IsDrill;

	RETURN IIF(N',' + @Section + N',' LIKE N'%,' + UPPER(@Code) + N',%', 1, 0);
END
GO

/* TEST CODE
SELECT	dbo.ufnPerfSectionEnabled(NULL, N'A'),		-- 1
		dbo.ufnPerfSectionEnabled(NULL, N'D1'),		-- 0
		dbo.ufnPerfSectionEnabled(N'all', N'D1'),	-- 1
		dbo.ufnPerfSectionEnabled(N'DRILL', N'B'),	-- 0
		dbo.ufnPerfSectionEnabled(N'a, d2', N'D2'),	-- 1
		dbo.ufnPerfSectionEnabled(N'D1', N'D')		-- 0
*/
