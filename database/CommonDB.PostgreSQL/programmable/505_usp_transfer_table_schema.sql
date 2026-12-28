-- [Transfer] 이 DB 의 사용자 테이블 컬럼 정보 (규칙 검사 / 쿼리 생성용)   (SQL Server: dbo.uspTransferTableSchema)
--   is_identity   : IDENTITY 컬럼과 serial(nextval 기본값) 컬럼
--   is_supported = false : oid · regclass 같은 이 DB 안의 번호 - 다른 DB 로 옮기면 뜻이 달라진다
--   '_' 로 시작하는 테이블, 확장이 만든 테이블, 파티션 조각(부모만 다룬다), 임시 테이블은 제외한다.
CREATE OR REPLACE FUNCTION usp_transfer_table_schema(
  p_schema_name  text DEFAULT NULL,
  p_table_name   text DEFAULT NULL
)
RETURNS TABLE (
  schema_name text, table_name text, column_id integer, column_name text, type_name text, type_text text,
  is_nullable boolean, is_identity boolean, is_computed boolean, is_supported boolean, pk_ordinal integer
)
LANGUAGE sql
STABLE
AS $$
  SELECT n.nspname::text, c.relname::text, a.attnum::integer, a.attname::text, t.typname::text, format_type(a.atttypid, a.atttypmod),
         NOT a.attnotnull,
         a.attidentity <> '' OR coalesce(pg_get_expr(d.adbin, d.adrelid) LIKE 'nextval(%', false),
         a.attgenerated <> '',
         NOT (t.typname LIKE 'reg%' AND t.typnamespace = 'pg_catalog'::regnamespace) AND a.atttypid NOT IN ('oid'::regtype, 'xid'::regtype, 'cid'::regtype, 'tid'::regtype, 'xid8'::regtype),
         array_position(pk.conkey, a.attnum)
  FROM   pg_class AS c
  JOIN   pg_namespace AS n ON n.oid = c.relnamespace
  JOIN   pg_attribute AS a ON a.attrelid = c.oid AND a.attnum > 0 AND NOT a.attisdropped
  JOIN   pg_type AS t ON t.oid = a.atttypid
  LEFT   JOIN pg_attrdef AS d ON d.adrelid = c.oid AND d.adnum = a.attnum
  LEFT   JOIN pg_constraint AS pk ON pk.conrelid = c.oid AND pk.contype = 'p'
  WHERE  c.relkind IN ('r', 'p') AND NOT c.relispartition AND c.relpersistence <> 't'
  AND    n.nspname NOT IN ('pg_catalog', 'information_schema')
  AND    c.relname NOT LIKE '\_%'
  AND    NOT EXISTS (SELECT 1 FROM pg_depend AS e WHERE e.classid = 'pg_class'::regclass AND e.objid = c.oid AND e.deptype = 'e')
  AND   (p_schema_name IS NULL OR n.nspname = p_schema_name)
  AND   (p_table_name IS NULL OR c.relname = p_table_name)
  ORDER  BY 1, 2, 3;
$$;