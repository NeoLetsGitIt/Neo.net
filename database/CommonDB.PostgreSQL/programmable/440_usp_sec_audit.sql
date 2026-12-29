-- [Security] 권한 점검   (SQL Server: dbo.uspSecAudit)
--   확인할 것을 1행씩 돌려준다. 읽기만 하고 아무것도 바꾸지 않는다.
--     서버  : ROLE_ATTR    SUPERUSER · CREATEROLE · BYPASSRLS · REPLICATION 을 가진 역할
--             ROLE_MEMBER  강한 역할(슈퍼유저, pg_execute_server_program 등)의 구성원
--             LOGIN_PWD    역할 이름과 같은 암호 / md5 로 저장된 암호
--             HBA          pg_hba.conf 가 암호 없이(trust) 또는 평문 암호(password)로 들이는 규칙 · 읽지 못한 줄
--             SSL_OFF      밖에서 접속할 수 있는데 암호화하지 않음
--     이 DB : PUBLIC_PERM  모든 사용자(PUBLIC)에게 준 스키마 CREATE · 테이블 권한
--             SECDEF       슈퍼유저 권한으로 도는 SECURITY DEFINER 함수인데 search_path 를 고정하지 않음 (가로채기 가능)
--   severity: 0 참고, 1 확인 필요, 2 위험        suggestion: 고칠 때 쓸 명령 (검토한 뒤 직접 실행)
--   슈퍼유저가 아니면 암호와 pg_hba.conf 를 볼 수 없다 → INCOMPLETE 로 알리고 나머지만 점검한다.
CREATE OR REPLACE FUNCTION ufn_sec_scram_matches(p_password text, p_verifier text)
RETURNS boolean
LANGUAGE plpgsql
IMMUTABLE STRICT
AS $$
-- 저장된 SCRAM-SHA-256 값이 이 암호로 만든 것인가 (RFC 5802). HMAC 은 확장 없이 sha256() 으로 계산한다. 64바이트가 넘는 암호는 보지 않는다
DECLARE
  v_part   text[] := regexp_match(p_verifier, '^SCRAM-SHA-256\$(\d+):([^$]+)\$([^:]+):');
  v_key    bytea := convert_to(p_password, 'UTF8');
  v_inner  bytea;
  v_outer  bytea;
  v_u      bytea;
  v_sum    bit(256);
BEGIN
  IF v_part IS NULL OR length(v_key) > 64 THEN
    RETURN false;
  END IF;
  v_inner := decode(repeat('36', 64), 'hex');
  v_outer := decode(repeat('5c', 64), 'hex');
  FOR i IN 0 .. length(v_key) - 1 LOOP
    v_inner := set_byte(v_inner, i, get_byte(v_key, i) # 54);
    v_outer := set_byte(v_outer, i, get_byte(v_key, i) # 92);
  END LOOP;
  v_u := sha256(v_outer || sha256(v_inner || decode(v_part[2], 'base64') || '\x00000001'::bytea));
  v_sum := ('x' || encode(v_u, 'hex'))::bit(256);
  FOR i IN 2 .. v_part[1]::integer LOOP
    v_u := sha256(v_outer || sha256(v_inner || v_u));
    v_sum := v_sum # ('x' || encode(v_u, 'hex'))::bit(256);
  END LOOP;
  -- StoredKey = H(HMAC(SaltedPassword, 'Client Key'))
  v_key := '\x'::bytea;
  FOR i IN 0 .. 3 LOOP
    v_key := v_key || int8send(substring(v_sum FROM i * 64 + 1 FOR 64)::bigint);
  END LOOP;
  v_inner := decode(repeat('36', 64), 'hex');
  v_outer := decode(repeat('5c', 64), 'hex');
  FOR i IN 0 .. 31 LOOP
    v_inner := set_byte(v_inner, i, get_byte(v_key, i) # 54);
    v_outer := set_byte(v_outer, i, get_byte(v_key, i) # 92);
  END LOOP;
  RETURN sha256(sha256(v_outer || sha256(v_inner || 'Client Key'::bytea))) = decode(v_part[3], 'base64');
END;
$$;

CREATE OR REPLACE FUNCTION usp_sec_audit(
  p_min_severity  integer DEFAULT 0   -- 1 = 참고 항목 제외
)
RETURNS TABLE (severity integer, check_code text, database_name text, principal_name text, verdict text, suggestion text)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_super  boolean := (SELECT r.rolsuper FROM pg_roles AS r WHERE r.rolname = current_user);
BEGIN
  CREATE TEMP TABLE IF NOT EXISTS tmp_sec_finding (severity integer, check_code text, database_name text, principal_name text, verdict text, suggestion text) ON COMMIT DELETE ROWS;
  DELETE FROM tmp_sec_finding;

  -- oid 10 = initdb 가 만든 슈퍼유저. 없앨 수 없으므로 참고로만
  INSERT INTO tmp_sec_finding
  SELECT CASE WHEN r.oid = 10 OR NOT r.rolcanlogin THEN 0 ELSE 1 END, 'ROLE_ATTR', NULL, r.rolname, a.name || CASE WHEN r.rolcanlogin THEN '' ELSE ' (로그인할 수 없는 역할)' END,
         CASE WHEN r.oid <> 10 THEN format('ALTER ROLE %I NO%s;', r.rolname, a.name) END
  FROM   pg_roles AS r
  CROSS JOIN LATERAL (VALUES ('SUPERUSER', r.rolsuper), ('CREATEROLE', r.rolcreaterole AND NOT r.rolsuper), ('BYPASSRLS', r.rolbypassrls AND NOT r.rolsuper), ('REPLICATION', r.rolreplication AND NOT r.rolsuper)) AS a(name, granted)
  WHERE  a.granted AND r.rolname NOT LIKE 'pg\_%';

  INSERT INTO tmp_sec_finding
  SELECT CASE WHEN g.rolsuper OR g.rolname IN ('pg_execute_server_program', 'pg_write_server_files', 'pg_read_server_files') THEN 2 ELSE 1 END,
         'ROLE_MEMBER', NULL, u.rolname,
         g.rolname || ' 구성원' || CASE WHEN g.rolsuper THEN ' (SET ROLE 로 슈퍼유저가 될 수 있음)' WHEN g.rolname IN ('pg_execute_server_program', 'pg_write_server_files', 'pg_read_server_files') THEN ' (서버의 명령 · 파일을 다뤄 슈퍼유저와 같아질 수 있음)' ELSE '' END,
         format('REVOKE %I FROM %I;', g.rolname, u.rolname)
  FROM   pg_auth_members AS m JOIN pg_roles AS g ON g.oid = m.roleid JOIN pg_roles AS u ON u.oid = m.member
  WHERE  u.rolname NOT LIKE 'pg\_%' AND NOT u.rolsuper
  AND   (g.rolsuper OR g.rolname IN ('pg_execute_server_program', 'pg_write_server_files', 'pg_read_server_files', 'pg_read_all_data', 'pg_write_all_data', 'pg_signal_backend', 'pg_create_subscription'));

  INSERT INTO tmp_sec_finding
  SELECT 1, 'SSL_OFF', NULL, '(서버 전체)', format('listen_addresses = %s 인데 ssl = off - 암호와 데이터가 평문으로 오감', current_setting('listen_addresses')), 'ALTER SYSTEM SET ssl = on;  -- 인증서(ssl_cert_file · ssl_key_file)를 먼저 준비'
  WHERE  current_setting('ssl') = 'off' AND current_setting('listen_addresses') NOT IN ('', 'localhost', '127.0.0.1', '::1');

  INSERT INTO tmp_sec_finding
  SELECT 1, 'PUBLIC_PERM', current_database(), 'PUBLIC', format('스키마 %s 에 CREATE : 모든 사용자가 개체를 만들 수 있음', n.nspname), format('REVOKE CREATE ON SCHEMA %I FROM PUBLIC;', n.nspname)
  FROM   pg_namespace AS n CROSS JOIN LATERAL aclexplode(n.nspacl) AS a
  WHERE  a.grantee = 0 AND a.privilege_type = 'CREATE'
  UNION ALL
  SELECT 1, 'PUBLIC_PERM', current_database(), 'PUBLIC', format('%s ON %s : 모든 사용자가 가짐', string_agg(a.privilege_type, ', ' ORDER BY a.privilege_type), c.oid::regclass), format('REVOKE %s ON %s FROM PUBLIC;', string_agg(a.privilege_type, ', ' ORDER BY a.privilege_type), c.oid::regclass)
  FROM   pg_class AS c JOIN pg_namespace AS n ON n.oid = c.relnamespace CROSS JOIN LATERAL aclexplode(c.relacl) AS a
  WHERE  a.grantee = 0 AND c.relkind IN ('r', 'p', 'v', 'm', 'f') AND n.nspname NOT IN ('pg_catalog', 'information_schema') AND n.nspname NOT LIKE 'pg\_%'
  AND    NOT EXISTS (SELECT 1 FROM pg_depend AS d WHERE d.classid = 'pg_class'::regclass AND d.objid = c.oid AND d.deptype = 'e')
  GROUP  BY c.oid;

  INSERT INTO tmp_sec_finding
  SELECT 1, 'SECDEF', current_database(), o.rolname, format('%s : SECURITY DEFINER 인데 search_path 를 고정하지 않음', p.oid::regprocedure), format('ALTER FUNCTION %s SET search_path = pg_catalog, %I, pg_temp;', p.oid::regprocedure, n.nspname)
  FROM   pg_proc AS p JOIN pg_roles AS o ON o.oid = p.proowner JOIN pg_namespace AS n ON n.oid = p.pronamespace
  WHERE  p.prosecdef AND o.rolsuper AND n.nspname NOT IN ('pg_catalog', 'information_schema')
  AND    NOT EXISTS (SELECT 1 FROM unnest(p.proconfig) AS c WHERE c LIKE 'search\_path=%')
  AND    NOT EXISTS (SELECT 1 FROM pg_depend AS d WHERE d.classid = 'pg_proc'::regclass AND d.objid = p.oid AND d.deptype = 'e');

  IF v_super THEN
    INSERT INTO tmp_sec_finding
    SELECT CASE WHEN x.same AND r.rolcanlogin THEN 2 ELSE 1 END, 'LOGIN_PWD', NULL, r.rolname,
           CASE WHEN x.same THEN '암호가 역할 이름과 같음' ELSE '암호가 md5 로 저장됨 (약하고, 앞으로 지원이 없어짐)' END || CASE WHEN r.rolcanlogin THEN '' ELSE ' (로그인할 수 없는 역할)' END,
           format('ALTER ROLE %I PASSWORD ''...'';', r.rolname)
    FROM   pg_authid AS r
    CROSS JOIN LATERAL (SELECT r.rolpassword = 'md5' || md5(r.rolname || r.rolname) OR ufn_sec_scram_matches(r.rolname, r.rolpassword) AS same) AS x
    WHERE  r.rolpassword IS NOT NULL AND (x.same OR r.rolpassword LIKE 'md5%');

    INSERT INTO tmp_sec_finding
    SELECT CASE WHEN h.error IS NOT NULL THEN 1 WHEN h.auth_method = 'trust' AND h.type <> 'local' AND NOT coalesce(h.address IN ('127.0.0.1', '::1', 'localhost', 'samehost'), false) THEN 2 ELSE 1 END,
           'HBA', NULL, coalesce(array_to_string(h.user_name, ','), '?'),
           CASE WHEN h.error IS NOT NULL THEN format('pg_hba.conf %s번째 줄을 읽지 못함: %s', h.line_number, h.error)
                ELSE format('pg_hba.conf %s번째 줄: %s %s %s - %s', h.line_number, h.type, array_to_string(h.database, ','), coalesce(h.address, '(소켓)'),
                           CASE h.auth_method WHEN 'trust' THEN '암호 없이 들어옴 (trust)' ELSE '암호를 평문으로 보냄 (password)' END) END,
           CASE WHEN h.error IS NULL THEN 'pg_hba.conf 의 그 줄을 scram-sha-256 으로 고친 뒤 SELECT pg_reload_conf();' ELSE 'pg_hba.conf 의 그 줄을 고친 뒤 SELECT pg_reload_conf();' END
    FROM   pg_hba_file_rules AS h
    WHERE  h.error IS NOT NULL OR h.auth_method IN ('trust', 'password');
  ELSE
    INSERT INTO tmp_sec_finding VALUES (1, 'INCOMPLETE', NULL, current_user, '슈퍼유저가 아니라 암호(LOGIN_PWD)와 pg_hba.conf(HBA)는 점검하지 못함', NULL);
  END IF;

  RETURN QUERY
  SELECT f.severity, f.check_code, f.database_name, f.principal_name, f.verdict, f.suggestion FROM tmp_sec_finding AS f
  WHERE  f.severity >= coalesce(p_min_severity, 0)
  ORDER  BY f.severity DESC, f.check_code, f.database_name, f.principal_name, f.verdict;
END;
$$;

/* TEST CODE
SELECT * FROM usp_sec_audit();
SELECT * FROM usp_sec_audit(1);
*/
