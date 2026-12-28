-- [Model] 두 명세 문서 비교: 종류마다 다른 개체 수 (모두 0 이면 같다)   (SQL Server: dbo.uspCheckSchemaEqualityByXML)
--   무엇이 다른지는 usp_compare_schema_object(p_source, p_target, 종류) 로 본다.   오류: CF002 문서가 없음
CREATE OR REPLACE FUNCTION usp_check_schema_equality_by_json(
  p_source  json,
  p_target  json
)
RETURNS TABLE (catalog_name text, object_type integer, type_name text, mismatch_count bigint)
LANGUAGE plpgsql
STABLE
AS $$
#variable_conflict use_column
BEGIN
  IF p_source IS NULL OR p_target IS NULL THEN
    RAISE EXCEPTION '비교할 명세 문서가 없습니다.' USING ERRCODE = 'CF002';
  END IF;

  RETURN QUERY
  SELECT coalesce(p_source ->> 'catalog', p_target ->> 'catalog'), t.object_type, t.type_name,
         (SELECT count(DISTINCT c.object_name) FROM usp_compare_schema_object(p_source, p_target, t.object_type) AS c)
  FROM   ufn_schema_object_type() AS t
  ORDER  BY t.object_type;
END;
$$;