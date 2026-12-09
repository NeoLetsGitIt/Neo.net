CREATE FUNCTION [dbo].[ufnModifySourceString]
(
	@SourceString	 NVARCHAR(MAX)
)	RETURNS NVARCHAR(MAX)
BEGIN
	DECLARE @Result NVARCHAR(MAX) = ISNULL(@SourceString, '');

	SET @Result = REPLACE(@Result, '[', '');
	SET @Result = REPLACE(@Result, ']', '');
	SET @Result = REPLACE(@Result, CHAR(13), ' ');   -- CR -> 공백
	SET @Result = REPLACE(@Result, CHAR(10), ' ');   -- LF -> 공백
	SET @Result = REPLACE(@Result, CHAR(9), ' ');    -- TAB -> 공백
	SET @Result = REPLACE(@Result, NCHAR(160), ' '); -- nbsp -> 공백
	SET @Result = REPLACE(@Result, NCHAR(12288), ' ');-- 전각 공백 -> 공백

	WHILE CHARINDEX('  ', @Result) > 0
		SET @Result = REPLACE(@Result, '  ', ' ');

	SET @Result = TRIM(@Result);

	RETURN @Result
/*
	RETURN 
		REPLACE( 
			REPLACE( 
				REPLACE( 
					TRIM( 
						REPLACE( 
							REPLACE(@SourceString,
							'[', ''),
						']', '')
					), CHAR(13), ''
				), CHAR(10), ''
			), CHAR(9), ''
		)
*/
END
GO