-- 화면의 기능은 CommonDB 에 기록된 마지막 백업 파일을 찾아 쓴다. 기록이 없는 서버에서는 <백업 파일> 자리에 덤프(.sql) 파일의 경로를 넣는다.
-- 나온 명령을 DB 마다 step 순서로 cmd 나 bash 에서 실행한다. 원본을 건드리지 않고 '{DB}_restore_test' 에 복원했다가 지운다.
-- 덤프를 --databases 로 받았으면 파일 안에 원본 DB 이름이 있어 원본을 덮어쓴다: 파일에 USE 나 CREATE DATABASE 가 없는지 먼저 확인한다.
SET @neo_filter = COALESCE({{p_databases}}, 'USER_DATABASES');   -- USER_DATABASES 또는 DB 이름 (쉼표로 나열)
SET @neo_conn = CONCAT('-h ', @@hostname, ' -P ', @@port, ' -u "', SUBSTRING_INDEX(SESSION_USER(), '@', 1), '" -p');
SELECT s.SCHEMA_NAME AS database_name, n.step,
       ELT(n.step, CONCAT('mariadb-admin ', @neo_conn, ' create "', s.SCHEMA_NAME, '_restore_test"'),
                   CONCAT('mariadb ', @neo_conn, ' "', s.SCHEMA_NAME, '_restore_test" < "<백업 파일>"'),
                   CONCAT('mariadb-check ', @neo_conn, ' --check "', s.SCHEMA_NAME, '_restore_test"'),
                   CONCAT('mariadb-admin ', @neo_conn, ' --force drop "', s.SCHEMA_NAME, '_restore_test"')) AS command
FROM   information_schema.SCHEMATA AS s
CROSS  JOIN (SELECT 1 AS step UNION ALL SELECT 2 UNION ALL SELECT 3 UNION ALL SELECT 4) AS n
WHERE  s.SCHEMA_NAME NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema') AND RIGHT(s.SCHEMA_NAME, 13) <> '_restore_test'
AND   (@neo_filter IN ('USER_DATABASES', 'ALL_DATABASES') OR FIND_IN_SET(BINARY s.SCHEMA_NAME, BINARY REPLACE(@neo_filter, ', ', ',')) > 0)
ORDER  BY 1, 2;

-- 원본과 복원본의 개체 수 비교: step 3 뒤에 실행한다 (덤프가 중간에 잘려도 복원은 오류 없이 끝날 수 있다)
SELECT t.TABLE_SCHEMA AS database_name, t.TABLE_TYPE AS table_type, COUNT(*) AS objects
FROM   information_schema.TABLES AS t WHERE t.TABLE_SCHEMA NOT IN ('mysql', 'sys', 'information_schema', 'performance_schema')
GROUP  BY t.TABLE_SCHEMA, t.TABLE_TYPE ORDER BY 1, 2;
