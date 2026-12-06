-- 카탈로그 값(타입명, 바이트 길이, 정밀도, 소수 자릿수)으로 DDL 에 쓸 데이터 타입 문자열을 만든다.
--   nvarchar, 100       -> [nvarchar](50)
--   varchar, -1         -> [varchar](MAX)
--   decimal, 19, 4      -> [decimal](19, 4)
--   사용자 정의 타입      -> [schema].[type]
-- 길이/정밀도 정보가 없으면(예전 XML) 타입명만 돌려준다.
CREATE FUNCTION [dbo].[ufnFormatDataType]
(
	@TypeName			SYSNAME,
	@TypeSchemaName		SYSNAME,
	@IsUserDefined		BIT,
	@MaxLength			INT,
	@Precision			INT,
	@Scale				INT
)	RETURNS NVARCHAR(300)
AS
BEGIN
	IF @IsUserDefined = 1
		RETURN QUOTENAME(ISNULL(@TypeSchemaName, N'dbo')) + N'.' + QUOTENAME(@TypeName)

	DECLARE @Name SYSNAME = LOWER(@TypeName)

	IF @Name IN (N'varchar', N'char', N'varbinary', N'binary')
		RETURN QUOTENAME(@Name) + ISNULL(N'(' + IIF(@MaxLength = -1, N'MAX', CAST(@MaxLength AS NVARCHAR(10))) + N')', N'')

	IF @Name IN (N'nvarchar', N'nchar')
		RETURN QUOTENAME(@Name) + ISNULL(N'(' + IIF(@MaxLength = -1, N'MAX', CAST(@MaxLength / 2 AS NVARCHAR(10))) + N')', N'')

	IF @Name IN (N'decimal', N'numeric')
		RETURN QUOTENAME(@Name) + ISNULL(N'(' + CAST(@Precision AS NVARCHAR(10)) + N', ' + CAST(@Scale AS NVARCHAR(10)) + N')', N'')

	IF @Name IN (N'datetime2', N'time', N'datetimeoffset')
		RETURN QUOTENAME(@Name) + ISNULL(N'(' + CAST(@Scale AS NVARCHAR(10)) + N')', N'')

	RETURN QUOTENAME(@TypeName)
END
GO

/* TEST CODE
SELECT	dbo.ufnFormatDataType(N'nvarchar', N'sys', 0, 100, 0, 0),		-- [nvarchar](50)
		dbo.ufnFormatDataType(N'varbinary', N'sys', 0, -1, 0, 0),		-- [varbinary](MAX)
		dbo.ufnFormatDataType(N'decimal', N'sys', 0, 9, 19, 4),			-- [decimal](19, 4)
		dbo.ufnFormatDataType(N'datetime2', N'sys', 0, 8, 27, 7),		-- [datetime2](7)
		dbo.ufnFormatDataType(N'Flag', N'dbo', 1, 1, 1, 0)				-- [dbo].[Flag]
*/
