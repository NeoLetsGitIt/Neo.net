-- [Performance] 08 인덱스 / 테이블 구조   (SQL Server: dbo.uspPerfIndex)
--   "찾는 비용" 과 "유지하는 비용" 의 균형을 본다. 사용 횟수는 통계 초기화 이후 누적이고 이 서버만 센다 (읽기 복제본의 사용은 따로 확인).
--   [A] 테이블 크기 [B] 인덱스 정의 · 사용 [C] 인덱스 I/O [D-1] 안 쓰는 인덱스 [D-2] 중복 인덱스 [E] 순차 스캔이 많은 테이블 [F] 부풀림 추정
--   [D1] 인덱스로 찾고 테이블을 많이 읽는 곳 [D2] 순차 스캔 행 수 [D3] HOT 갱신 · 죽은 행 [D4] 버퍼 경합 [D5] 인덱스 하나 상세 [D6] 테이블을 참조하는 함수 · 뷰
--   p_section: NULL = 수집 섹션만, 'A,C' = 나열한 섹션만, 'ALL' = 전부, 'DRILL' = D1, D2 ... 만.  결과 모양은 402_ufn_perf_run.sql 참고.
CREATE OR REPLACE FUNCTION usp_perf_index(
  p_section  text DEFAULT NULL,
  p_min_activity  bigint DEFAULT 0,   -- [B] 이 횟수(스캔) 미만의 인덱스는 제외
  p_table_filter  text DEFAULT NULL,   -- [B][F] 'schema.table' LIKE 패턴
  p_index_name  text DEFAULT NULL,   -- [D5] 대상 인덱스. NULL = 스캔이 가장 많은 인덱스
  p_table  text DEFAULT NULL   -- [D6] 대상 테이블. NULL = 활동이 가장 많은 테이블
)
RETURNS TABLE (section text, title text, row_no bigint, data json)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'A', '테이블 크기 상위 30', $q$
SELECT s.relid::regclass::text AS table_name, s.n_live_tup AS rows, pg_size_pretty(pg_table_size(s.relid)) AS table_size, pg_size_pretty(pg_indexes_size(s.relid)) AS index_size, (SELECT count(*) FROM pg_index AS i WHERE i.indrelid = s.relid) AS indexes
FROM   pg_stat_user_tables AS s ORDER BY pg_total_relation_size(s.relid) DESC LIMIT 30
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'B', '인덱스 정의 / 사용', $q$
SELECT s.relid::regclass::text AS table_name, s.indexrelname AS index_name, s.idx_scan, s.last_idx_scan, s.idx_tup_read, s.idx_tup_fetch, pg_size_pretty(pg_relation_size(s.indexrelid)) AS size, pg_get_indexdef(s.indexrelid) AS definition
FROM   pg_stat_user_indexes AS s WHERE s.idx_scan >= ($1)[1]::bigint AND (($1)[2]::text IS NULL OR s.schemaname || '.' || s.relname LIKE ($1)[2]) ORDER BY s.idx_scan DESC LIMIT 200
$q$, NULL, ARRAY[p_min_activity::text, p_table_filter, p_index_name, p_table]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'C', '인덱스 I/O (상위 25)', $q$
SELECT relid::regclass::text AS table_name, indexrelname AS index_name, idx_blks_read, idx_blks_hit, round(100.0 * idx_blks_hit / nullif(idx_blks_hit + idx_blks_read, 0), 2) AS hit_pct FROM pg_statio_user_indexes WHERE idx_blks_hit + idx_blks_read > 0 ORDER BY idx_blks_read DESC LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D-1', '안 쓰는 인덱스 (스캔 0, PK · UNIQUE 제외)', $q$
SELECT s.relid::regclass::text AS table_name, s.indexrelname AS index_name, pg_size_pretty(pg_relation_size(s.indexrelid)) AS size, t.n_tup_ins + t.n_tup_upd + t.n_tup_del AS writes
FROM   pg_stat_user_indexes AS s JOIN pg_index AS i ON i.indexrelid = s.indexrelid JOIN pg_stat_user_tables AS t ON t.relid = s.relid
WHERE  s.idx_scan = 0 AND NOT i.indisunique AND NOT EXISTS (SELECT 1 FROM pg_constraint AS c WHERE c.conindid = s.indexrelid) ORDER BY pg_relation_size(s.indexrelid) DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D-2', '중복 / 포함관계 인덱스 (선두 키가 같은 것)', $q$
SELECT a.indrelid::regclass::text AS table_name, a.indexrelid::regclass::text AS shorter, b.indexrelid::regclass::text AS covered_by, pg_size_pretty(pg_relation_size(a.indexrelid)) AS size, a.indisunique AS shorter_is_unique
FROM   pg_index AS a JOIN pg_class AS ac ON ac.oid = a.indexrelid JOIN pg_index AS b ON b.indrelid = a.indrelid AND b.indexrelid <> a.indexrelid JOIN pg_class AS bc ON bc.oid = b.indexrelid AND bc.relam = ac.relam
WHERE  a.indrelid >= 16384 AND a.indexprs IS NULL AND b.indexprs IS NULL AND a.indpred::text IS NOT DISTINCT FROM b.indpred::text
AND    (b.indkey::text || ' ') LIKE (a.indkey::text || ' %') AND (b.indclass::text || ' ') LIKE (a.indclass::text || ' %') AND (b.indoption::text || ' ') LIKE (a.indoption::text || ' %')
AND    (a.indkey::text <> b.indkey::text OR a.indexrelid > b.indexrelid) AND NOT (a.indisunique AND NOT b.indisunique) ORDER BY pg_relation_size(a.indexrelid) DESC
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'E', '순차 스캔이 많은 테이블 (인덱스 후보, 1천 행 이상)', $q$
SELECT relid::regclass::text AS table_name, seq_scan, last_seq_scan, seq_tup_read, seq_tup_read / nullif(seq_scan, 0) AS avg_rows, idx_scan, n_live_tup FROM pg_stat_user_tables WHERE seq_scan > 0 AND n_live_tup >= 1000 ORDER BY seq_tup_read DESC LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'F', '부풀림 추정 (100 페이지 이상)', $q$
SELECT table_name, index_name, is_valid, pages, pg_size_pretty(size_bytes) AS size, bloat_pct FROM ufn_index_bloat(($1)[2]) WHERE pages >= 100 OR NOT is_valid ORDER BY bloat_pct DESC NULLS LAST LIMIT 50
$q$, NULL, ARRAY[p_min_activity::text, p_table_filter, p_index_name, p_table]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D1', 'DRILL: 인덱스로 찾은 뒤 테이블을 많이 읽는 곳 (INCLUDE / VACUUM 검토)', $q$
SELECT s.relid::regclass::text AS table_name, s.indexrelname AS index_name, s.idx_scan, s.idx_tup_fetch, s.idx_tup_fetch / nullif(s.idx_scan, 0) AS fetch_per_scan, round(100.0 * c.relallvisible / nullif(c.relpages, 0), 1) AS all_visible_pct
FROM   pg_stat_user_indexes AS s JOIN pg_class AS c ON c.oid = s.relid WHERE s.idx_tup_fetch > 0 ORDER BY s.idx_tup_fetch DESC LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D2', 'DRILL: 블록을 많이 읽는 문장 (스캔 의심)', $q$
SELECT queryid, calls, (shared_blks_hit + shared_blks_read) / calls AS avg_blks, rows / calls AS avg_rows, left(regexp_replace(query, '\s+', ' ', 'g'), 300) AS query FROM pg_stat_statements WHERE calls > 0 ORDER BY (shared_blks_hit + shared_blks_read) / calls DESC LIMIT 25
$q$, 'pg_stat_statements');

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D3', 'DRILL: HOT 갱신 비율 / 죽은 행', $q$
SELECT relid::regclass::text AS table_name, n_tup_upd, n_tup_hot_upd, round(100.0 * n_tup_hot_upd / nullif(n_tup_upd, 0), 1) AS hot_pct, n_tup_newpage_upd, n_dead_tup, last_autovacuum FROM pg_stat_user_tables WHERE n_tup_upd + n_dead_tup > 0 ORDER BY n_tup_upd - n_tup_hot_upd DESC LIMIT 25
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D4', 'DRILL: 지금 버퍼 경합을 겪는 세션', $q$
SELECT pid, wait_event_type, wait_event, left(query, 300) AS query FROM pg_stat_activity WHERE wait_event_type = 'BufferPin' OR (wait_event_type = 'LWLock' AND wait_event LIKE 'Buffer%')
$q$);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D5', 'DRILL: 인덱스 상세 (지우기 전에 확인)', $q$
SELECT s.indexrelid::regclass::text AS index_name, s.idx_scan, s.last_idx_scan, i.indisprimary, i.indisunique, i.indisvalid, i.indisreplident, (SELECT array_agg(c.conname) FROM pg_constraint AS c WHERE c.conindid = s.indexrelid) AS used_by_constraints, pg_get_indexdef(s.indexrelid) AS definition
FROM   pg_stat_user_indexes AS s JOIN pg_index AS i ON i.indexrelid = s.indexrelid WHERE s.indexrelid = coalesce(to_regclass(($1)[3])::oid, (SELECT x.indexrelid FROM pg_stat_user_indexes AS x WHERE ($1)[3]::text IS NULL ORDER BY x.idx_scan DESC LIMIT 1))
$q$, NULL, ARRAY[p_min_activity::text, p_table_filter, p_index_name, p_table]);

  RETURN QUERY SELECT * FROM ufn_perf_run(p_section, 'D6', 'DRILL: 테이블을 참조하는 함수 · 뷰', $q$
WITH t AS (SELECT coalesce(to_regclass(($1)[4])::oid, (SELECT s.relid FROM pg_stat_user_tables AS s WHERE ($1)[4]::text IS NULL ORDER BY coalesce(s.seq_scan, 0) + coalesce(s.idx_scan, 0) + s.n_tup_ins + s.n_tup_upd + s.n_tup_del DESC LIMIT 1)) AS oid)
SELECT t.oid::regclass::text AS table_name, 'FUNCTION' AS type, p.oid::regprocedure::text AS name FROM t JOIN pg_class AS c ON c.oid = t.oid JOIN pg_proc AS p ON p.prosrc ~* ('\m' || regexp_replace(c.relname, '([^[:alnum:]_])', '\\\1', 'g') || '\M') WHERE p.pronamespace NOT IN ('pg_catalog'::regnamespace, 'information_schema'::regnamespace)
UNION  SELECT t.oid::regclass::text, 'VIEW', r.ev_class::regclass::text FROM t JOIN pg_depend AS d ON d.refobjid = t.oid AND d.classid = 'pg_rewrite'::regclass JOIN pg_rewrite AS r ON r.oid = d.objid ORDER BY 2, 3
$q$, NULL, ARRAY[p_min_activity::text, p_table_filter, p_index_name, p_table]);
END;
$$;