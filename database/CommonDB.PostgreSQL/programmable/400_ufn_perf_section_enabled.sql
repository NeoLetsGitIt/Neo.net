-- [Performance] 섹션 선택 판정   (SQL Server: dbo.ufnPerfSectionEnabled)
--   NULL = 수집 섹션만 (D1, D2 ... 는 제외), 'ALL' = 전부, 'DRILL' = D1, D2 ... 만, 'A,C,D2' = 나열한 섹션만 (대소문자 · 공백 무시, 구분자 , ;)
CREATE OR REPLACE FUNCTION ufn_perf_section_enabled(p_section text, p_code text)
RETURNS boolean
LANGUAGE sql
IMMUTABLE
AS $$
  SELECT CASE
           WHEN p_section IS NULL THEN p_code !~ '^D[0-9]'
           WHEN upper(btrim(p_section)) = 'ALL' THEN true
           WHEN upper(btrim(p_section)) = 'DRILL' THEN p_code ~ '^D[0-9]'
           ELSE upper(p_code) = ANY (string_to_array(translate(upper(p_section), '; ', ','), ','))
         END;
$$;