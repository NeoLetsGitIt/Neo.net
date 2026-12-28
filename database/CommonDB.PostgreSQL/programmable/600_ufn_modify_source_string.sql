-- [Model] 정의 문자열 비교용 정리: 줄바꿈 · 탭 · 특수 공백을 공백 하나로, 앞뒤 공백 제거   (SQL Server: dbo.ufnModifySourceString)
CREATE OR REPLACE FUNCTION ufn_modify_source_string(p_source text)
RETURNS text
LANGUAGE sql
IMMUTABLE
AS $$
  SELECT btrim(regexp_replace(translate(coalesce(p_source, ''), chr(160) || chr(12288), '  '), '\s+', ' ', 'g'));
$$;