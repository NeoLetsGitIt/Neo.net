-- 진단에 필요한 권한만 역할로 준다. 관리자가 실행한다. 사용자 테이블의 데이터는 볼 수 없다. 실행 중인 쿼리의 문장은 보인다.
-- 아래는 명령을 만들기만 한다. command 를 검토하고 차례로 실행한다. 이미 있는 계정이어야 한다 (이름@호스트, 호스트를 빼면 %).
SET @neo_login = COALESCE({{p_login_name}}, '<계정>');
SET @neo_role = UPPER(COALESCE({{p_role}}, 'READER'));   -- READER / OPERATOR
SELECT x.step, x.command
FROM  (SELECT CONCAT(QUOTE(SUBSTRING_INDEX(@neo_login, '@', 1)), '@', QUOTE(IF(LOCATE('@', @neo_login) > 0, SUBSTRING_INDEX(@neo_login, '@', -1), '%'))) AS account, @neo_role AS role) AS a
CROSS JOIN LATERAL (
  SELECT 1 AS step, 'CREATE ROLE IF NOT EXISTS ''dba_reader''' AS command
  UNION ALL SELECT 2, 'GRANT PROCESS, REPLICATION CLIENT, SHOW DATABASES ON *.* TO ''dba_reader'''
  UNION ALL SELECT 3, 'GRANT SELECT ON performance_schema.* TO ''dba_reader'''
  UNION ALL SELECT 4, IF(a.role = 'OPERATOR', 'CREATE ROLE IF NOT EXISTS ''dba_operator''', NULL)
  UNION ALL SELECT 5, IF(a.role = 'OPERATOR', 'GRANT ''dba_reader'' TO ''dba_operator''', NULL)
  -- 덤프에는 이 밖에 백업할 DB 의 SELECT 가 필요하다: 그 DB 에만 따로 준다
  UNION ALL SELECT 6, IF(a.role = 'OPERATOR', 'GRANT RELOAD, LOCK TABLES, SHOW VIEW, TRIGGER, EVENT, CONNECTION_ADMIN, BINLOG_ADMIN ON *.* TO ''dba_operator''', NULL)
  UNION ALL SELECT 7, CONCAT('GRANT ', IF(a.role = 'OPERATOR', '''dba_operator''', '''dba_reader'''), ' TO ', a.account)
  UNION ALL SELECT 8, CONCAT('ALTER USER ', a.account, ' DEFAULT ROLE ALL')
) AS x
WHERE  x.command IS NOT NULL ORDER BY x.step;
