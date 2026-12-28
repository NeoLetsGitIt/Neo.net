-- [Model] 두 명세 문서에서 한 종류의 개체를 비교   (SQL Server: dbo.uspCompareSchemaObject)
--   difference: SOURCE_ONLY(대상에 없음) / TARGET_ONLY(원본에 없음) / DIFFERENT(다른 속성마다 한 행).  column_id 는 비교하지 않는다.
--   정의 문자열은 공백 · 줄바꿈 차이를 무시한다 (ufn_modify_source_string).   오류: CF005 없는 종류 번호
CREATE OR REPLACE FUNCTION usp_compare_schema_object(
  p_source       json,
  p_target       json,
  p_object_type  integer
)
RETURNS TABLE (catalog_name text, object_type text, object_name text, difference text, field text, source_value text, target_value text)
LANGUAGE plpgsql
STABLE
AS $$
#variable_conflict use_column
DECLARE
  v_type  text;
  v_keys  text[];
BEGIN
  SELECT t.type_name, t.key_columns INTO v_type, v_keys FROM ufn_schema_object_type() AS t WHERE t.object_type = p_object_type;
  IF v_type IS NULL THEN
    RAISE EXCEPTION '없는 개체 종류 번호입니다 (1~17): %', p_object_type USING ERRCODE = 'CF005';
  END IF;

  RETURN QUERY
  WITH src AS (
    SELECT (SELECT string_agg(j.v ->> k.c, '.' ORDER BY k.no) FROM unnest(v_keys) WITH ORDINALITY AS k(c, no)) AS name, j.v FROM json_array_elements(p_source -> (v_type || '_LIST')) AS j(v)
  ), tgt AS (
    SELECT (SELECT string_agg(j.v ->> k.c, '.' ORDER BY k.no) FROM unnest(v_keys) WITH ORDINALITY AS k(c, no)) AS name, j.v FROM json_array_elements(p_target -> (v_type || '_LIST')) AS j(v)
  )
  SELECT coalesce(p_source ->> 'catalog', p_target ->> 'catalog'), v_type, coalesce(s.name, t.name),
         CASE WHEN t.name IS NULL THEN 'SOURCE_ONLY' WHEN s.name IS NULL THEN 'TARGET_ONLY' ELSE 'DIFFERENT' END, f.field, f.sv, f.tv
  FROM   src AS s
  FULL   JOIN tgt AS t ON t.name = s.name
  LEFT   JOIN LATERAL (
    SELECT coalesce(a.key, b.key) AS field, a.value AS sv, b.value AS tv
    FROM   json_each_text(s.v) AS a
    FULL   JOIN json_each_text(t.v) AS b ON b.key = a.key
    WHERE  s.name IS NOT NULL AND t.name IS NOT NULL AND coalesce(a.key, b.key) <> 'column_id'
    AND    ufn_modify_source_string(a.value) <> ufn_modify_source_string(b.value)) AS f ON true
  WHERE  s.name IS NULL OR t.name IS NULL OR f.field IS NOT NULL
  ORDER  BY 3, 5;
END;
$$;