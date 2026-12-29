-- 화면의 기능은 CommonDB 에 기록된 마지막 백업 파일을 찾아 쓴다. 기록이 없는 서버에서는 <백업 파일> 자리에 pg_dump --format=custom 파일의 경로를 넣는다.
-- 나온 명령을 DB 마다 step 순서로 cmd 나 bash 에서 실행한다. 원본을 건드리지 않고 '{DB}_restore_test' 에 복원했다가 지운다.
WITH tok AS (
  SELECT btrim(v) AS t FROM regexp_split_to_table({{p_databases}}, '[,;]') AS v WHERE btrim(v) <> ''
),
db AS (
  SELECT d.datname::text AS name FROM pg_database AS d
  WHERE  d.datallowconn AND d.datname NOT IN ('postgres', 'template1') AND d.datname NOT LIKE '%\_restore\_test'
  AND    EXISTS (SELECT 1 FROM tok WHERE t NOT LIKE '-%' AND (t IN ('USER_DATABASES', 'ALL_DATABASES') OR d.datname LIKE t))
  AND    NOT EXISTS (SELECT 1 FROM tok WHERE t LIKE '-%' AND d.datname LIKE btrim(substr(t, 2)))
),
c AS (
  SELECT format('-h %s -p %s -U "%s"', coalesce(host(inet_server_addr()), 'localhost'), current_setting('port'), session_user) AS conn
)
SELECT db.name AS database_name, s.step, s.command
FROM   db CROSS JOIN c
CROSS  JOIN LATERAL (VALUES
  (1, format('createdb %s --template=template0 "%s_restore_test"', c.conn, db.name)),
  (2, format('pg_restore %s --exit-on-error --dbname="%s_restore_test" "<백업 파일>"', c.conn, db.name)),
  (3, format('pg_amcheck %s --install-missing "%s_restore_test"', c.conn, db.name)),
  (4, format('dropdb %s --if-exists "%s_restore_test"', c.conn, db.name))) AS s(step, command)
ORDER  BY db.name, s.step;
