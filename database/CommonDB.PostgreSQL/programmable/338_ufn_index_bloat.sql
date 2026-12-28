-- [Maintenance] B-tree 인덱스 부풀림 추정 (usp_maint_index, usp_perf_index [F] 가 쓴다)
--   예상 페이지 = 행 수 × (평균 키 폭 + 튜플 머리 8 + 줄 포인터 4) / 페이지 여유의 90%.  통계(pg_stats)로 계산한 추정치다.
--   B-tree 가 아닌 인덱스는 bloat_pct 가 NULL.
CREATE OR REPLACE FUNCTION ufn_index_bloat(p_table_filter text DEFAULT NULL)
RETURNS TABLE (
  index_oid oid, table_name text, index_name text, is_valid boolean, access_method text,
  pages integer, size_bytes bigint, bloat_pct numeric
)
LANGUAGE sql
STABLE
AS $$
  SELECT i.indexrelid, i.indrelid::regclass::text, i.indexrelid::regclass::text, i.indisvalid, am.amname::text,
         x.relpages, pg_relation_size(i.indexrelid),
         CASE WHEN am.amname = 'btree' AND x.relpages > 0 THEN
           round(greatest(0, 100.0 * (x.relpages - 1 - ceil(greatest(x.reltuples, 0) * (12 + w.width) / ((current_setting('block_size')::int - 40) * 0.9)))
                             / x.relpages)::numeric, 1) END
  FROM   pg_index AS i
  JOIN   pg_class AS x ON x.oid = i.indexrelid AND x.relkind = 'i' AND x.relpersistence <> 't'
  JOIN   pg_class AS t ON t.oid = i.indrelid
  JOIN   pg_namespace AS n ON n.oid = t.relnamespace AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast')
  JOIN   pg_am AS am ON am.oid = x.relam
  CROSS  JOIN LATERAL (
    SELECT coalesce(sum(coalesce(s.avg_width, 8)), 8) AS width
    FROM   pg_attribute AS a
    LEFT   JOIN pg_stats AS s ON s.schemaname = n.nspname AND s.attname = a.attname AND s.tablename IN (t.relname, x.relname)
    WHERE  a.attrelid = i.indexrelid AND a.attnum > 0
  ) AS w
  WHERE  p_table_filter IS NULL OR n.nspname || '.' || t.relname LIKE p_table_filter;
$$;