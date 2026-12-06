-- [Transfer] 규칙의 목록 속성 ('col:식;col:식') 을 행으로 나눈다 (replace_list / merge_list / init_list)
--   항목은 ';' 로, 컬럼과 식은 첫 ':' 로 나눈다. 빈 항목은 버린다.
--   is_valid = 0 : ':' 가 없거나 컬럼/식이 비어 있음
CREATE FUNCTION [dbo].[ufnTransferSplitList]
(
	@List	NVARCHAR(2000)
)
RETURNS TABLE
AS
RETURN
(
	SELECT	ordinal		= s.ordinal,
			item		= v.item,
			column_name	= CAST(IIF(p.pos > 1, LTRIM(RTRIM(LEFT(v.item, p.pos - 1))), NULL) AS NVARCHAR(128)),
			expression	= IIF(p.pos > 0, LTRIM(RTRIM(SUBSTRING(v.item, p.pos + 1, 2000))), NULL),
			is_valid	= CAST(IIF(p.pos > 1 AND LEN(LTRIM(RTRIM(SUBSTRING(v.item, p.pos + 1, 2000)))) > 0
								   AND LEN(LTRIM(RTRIM(LEFT(v.item, p.pos - 1)))) > 0, 1, 0) AS BIT)
	FROM	STRING_SPLIT(@List, N';', 1) AS s
	CROSS APPLY (SELECT item = LTRIM(RTRIM(s.value))) AS v
	CROSS APPLY (SELECT pos = CHARINDEX(N':', v.item)) AS p
	WHERE	v.item <> N''
);
GO

/* TEST CODE
SELECT * FROM dbo.ufnTransferSplitList(N'nickname:N''@T''+CAST(dbid AS NVARCHAR(20)); guild_id:0 ;bad;:x')
*/
