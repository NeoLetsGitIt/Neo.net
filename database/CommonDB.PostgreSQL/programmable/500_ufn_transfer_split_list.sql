-- [Transfer] 규칙의 목록 속성('col:식;col:식')을 행으로   (SQL Server: dbo.ufnTransferSplitList)
--   첫 ':' 앞이 컬럼, 뒤가 식. 식 안에 ';' 는 쓸 수 없다. is_valid = false : ':' 이 없거나 컬럼 · 식이 비어 있음.
CREATE OR REPLACE FUNCTION ufn_transfer_split_list(p_list text)
RETURNS TABLE (ordinal bigint, item text, column_name text, expression text, is_valid boolean)
LANGUAGE sql
IMMUTABLE
AS $$
  SELECT s.no, btrim(s.v), btrim(split_part(s.v, ':', 1)), btrim(substr(s.v, strpos(s.v, ':') + 1)),
         strpos(s.v, ':') > 0 AND btrim(split_part(s.v, ':', 1)) <> '' AND btrim(substr(s.v, strpos(s.v, ':') + 1)) <> ''
  FROM   unnest(string_to_array(p_list, ';')) WITH ORDINALITY AS s(v, no)
  WHERE  btrim(s.v) <> '';
$$;