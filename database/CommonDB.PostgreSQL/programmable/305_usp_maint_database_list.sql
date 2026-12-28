-- [Maintenance] 대상 DB 목록 해석   (SQL Server: dbo.uspMaintDatabaseList)
--   NULL = 현재 DB, 'USER_DATABASES', 'SYSTEM_DATABASES'(postgres, template1), 'ALL_DATABASES', 'Db1, Sales%'(이름 · LIKE 패턴), '-Db2'(제외)
--   접속할 수 없는 DB(datallowconn = false)는 항상 제외한다.
--   ※ PostgreSQL 함수는 접속한 DB 의 테이블만 볼 수 있다. 그래서 여러 DB 를 받는 것은 usp_maint_backup 과 usp_maint_database_option 뿐이고,
--     나머지 usp_maint_* 는 접속한 DB 만 다룬다 (DB 마다 접속해서 부른다).
CREATE OR REPLACE FUNCTION usp_maint_database_list(p_databases text DEFAULT NULL)
RETURNS TABLE (database_name text, database_id oid, is_system boolean, is_current boolean, size_bytes bigint)
LANGUAGE sql
STABLE
AS $$
  WITH tok AS (
    SELECT btrim(v) AS t
    FROM   regexp_split_to_table(coalesce(p_databases, current_database()), '[,;]') AS v
    WHERE  btrim(v) <> ''
  ),
  db AS (
    SELECT d.datname::text AS name, d.oid, d.datname IN ('postgres', 'template1') AS is_system
    FROM   pg_database AS d
    WHERE  d.datallowconn
  )
  SELECT db.name, db.oid, db.is_system, db.name = current_database(),
         CASE WHEN has_database_privilege(db.oid, 'CONNECT') THEN pg_database_size(db.oid) END
  FROM   db
  WHERE  EXISTS (SELECT 1 FROM tok
                 WHERE  t NOT LIKE '-%'
                 AND   (t = 'ALL_DATABASES' OR (t = 'USER_DATABASES' AND NOT db.is_system) OR (t = 'SYSTEM_DATABASES' AND db.is_system)
                        OR db.name = t OR db.name LIKE t))
  AND NOT EXISTS (SELECT 1 FROM tok
                 WHERE  t LIKE '-%'
                 AND   ((t = '-USER_DATABASES' AND NOT db.is_system) OR (t = '-SYSTEM_DATABASES' AND db.is_system)
                        OR db.name = btrim(substr(t, 2)) OR db.name LIKE btrim(substr(t, 2))))
  ORDER  BY db.name;
$$;

/* TEST CODE
SELECT * FROM usp_maint_database_list();
SELECT * FROM usp_maint_database_list('USER_DATABASES, -test%');
*/