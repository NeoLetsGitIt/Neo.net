-- [Model] 명세 문서와 이 DB 비교   (SQL Server: dbo.uspCheckSchemaEqualityBetweenXMLandCatalog)
CREATE OR REPLACE FUNCTION usp_check_schema_equality_between_json_and_catalog(p_source json)
RETURNS TABLE (catalog_name text, object_type integer, type_name text, mismatch_count bigint)
LANGUAGE sql
STABLE
AS $$
  SELECT * FROM usp_check_schema_equality_by_json(p_source, usp_get_schema_from_db());
$$;