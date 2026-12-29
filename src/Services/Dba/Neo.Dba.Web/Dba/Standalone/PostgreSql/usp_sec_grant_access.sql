-- 진단에 필요한 권한만 역할로 준다. 사용자 테이블의 데이터는 볼 수 없다. 슈퍼유저가 실행한다.
-- 아래는 명령을 만들기만 한다. command 를 검토하고 차례로 실행한다 (psql 이면 끝의 ; 대신 \gexec). 회수: REVOKE dba_reader FROM 역할;
WITH a AS (
  SELECT {{p_login_name}} AS login, upper({{p_role}}) AS role   -- 이미 있는 역할, READER / OPERATOR
)
SELECT x.step, x.command
FROM   a CROSS JOIN LATERAL (VALUES
  (1, CASE WHEN to_regrole('dba_reader') IS NULL THEN 'CREATE ROLE dba_reader NOLOGIN' END),
  (2, 'GRANT pg_monitor TO dba_reader'),
  (3, format('GRANT CONNECT, TEMPORARY ON DATABASE %I TO dba_reader', current_database())),
  (4, CASE WHEN a.role = 'OPERATOR' AND to_regrole('dba_operator') IS NULL THEN 'CREATE ROLE dba_operator NOLOGIN' END),
  -- pg_maintain (17+) = 모든 테이블의 VACUUM · ANALYZE · REINDEX, pg_signal_backend = 다른 세션 끊기
  (5, CASE WHEN a.role = 'OPERATOR' THEN 'GRANT dba_reader, pg_checkpoint, pg_signal_backend' || CASE WHEN to_regrole('pg_maintain') IS NOT NULL THEN ', pg_maintain' ELSE '' END || ' TO dba_operator' END),
  (6, format('GRANT %I TO %s', CASE a.role WHEN 'OPERATOR' THEN 'dba_operator' ELSE 'dba_reader' END, coalesce(quote_ident(a.login), '<역할 이름>')))
) AS x(step, command)
WHERE  x.command IS NOT NULL ORDER BY x.step;
