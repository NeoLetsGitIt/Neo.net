-- [Security] 역할에 최소 권한 주기   (SQL Server: dbo.uspSecGrantAccess)
--   p_role = 'READER'   : dba_reader — 진단 조회. pg_monitor(통계 · 다른 세션 · 설정)와 이 DB 의 점검 · 유지보수 · 오류 기록 읽기.
--                         사용자 테이블의 데이터는 볼 수 없다. 단, 실행 중인 쿼리의 문장과 그 안의 값은 보인다.
--   p_role = 'OPERATOR' : dba_operator — READER + 상태 점검 저장, 유지보수 실행 기록, CHECKPOINT, 17 이상이면 VACUUM · ANALYZE · REINDEX (pg_maintain).
--                         기록은 지울 수 없다 → 이력 정리(usp_maint_cleanup_history)는 소유자가 한다.
--   함수는 부른 사람의 권한으로 돈다. usp_sec_audit 의 암호 · pg_hba.conf 점검과 서버 설정 변경은 슈퍼유저만 할 수 있다.
--   로그인 역할은 미리 만들어 둔다. 이미 있는 것은 건너뛰거나 다시 줘도 같다. 회수는 REVOKE dba_reader FROM ….
--   실행은 슈퍼유저가 한다.   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_sec_grant_access(
  p_login_name  text,                       -- 권한을 받을 로그인 역할
  p_role        text    DEFAULT 'READER',   -- READER / OPERATOR
  p_execute     boolean DEFAULT false
)
RETURNS TABLE (
  seq integer, database_name text, object_name text, action text, status text,
  duration_ms bigint, detail text, command text, error_message text
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_role  text := upper(p_role);
BEGIN
  IF v_role IS NULL OR v_role NOT IN ('READER', 'OPERATOR') THEN
    RAISE EXCEPTION '인자가 잘못되었습니다. p_role = READER / OPERATOR' USING ERRCODE = 'CF002';
  END IF;
  IF p_login_name IN ('dba_reader', 'dba_operator') OR NOT EXISTS (SELECT 1 FROM pg_roles AS r WHERE r.rolname = p_login_name) THEN
    RAISE EXCEPTION '역할이 없습니다: %. 먼저 CREATE ROLE … LOGIN 으로 만드세요.', p_login_name USING ERRCODE = 'CF002';
  END IF;

  PERFORM usp_maint_queue_create();

  INSERT INTO tmp_maint_queue (object_name, action, detail, command)
  SELECT x.obj, x.act, x.det, x.cmd
  FROM  (VALUES
    (1, false, 'dba_reader', 'CREATE_ROLE', CASE WHEN to_regrole('dba_reader') IS NOT NULL THEN '이미 있음' END, CASE WHEN to_regrole('dba_reader') IS NULL THEN 'CREATE ROLE dba_reader NOLOGIN' END),
    (2, false, 'dba_reader', 'GRANT', 'pg_monitor, 점검 · 유지보수 · 오류 기록 조회',
        format('GRANT pg_monitor TO dba_reader; GRANT CONNECT, TEMPORARY ON DATABASE %I TO dba_reader; GRANT USAGE ON SCHEMA public TO dba_reader; GRANT SELECT ON log_health_check, log_maintenance, log_error, log_database TO dba_reader', current_database())),
    (3, true, 'dba_operator', 'CREATE_ROLE', CASE WHEN to_regrole('dba_operator') IS NOT NULL THEN '이미 있음' END, CASE WHEN to_regrole('dba_operator') IS NULL THEN 'CREATE ROLE dba_operator NOLOGIN' END),
    (4, true, 'dba_operator', 'GRANT', 'dba_reader, 점검 · 유지보수 기록 쓰기, 유지보수 명령',
        'GRANT dba_reader, pg_checkpoint' || CASE WHEN to_regrole('pg_maintain') IS NOT NULL THEN ', pg_maintain' ELSE '' END || ' TO dba_operator; GRANT INSERT ON log_health_check TO dba_operator; GRANT INSERT, UPDATE ON log_maintenance TO dba_operator'),
    (5, false, p_login_name, 'GRANT', CASE v_role WHEN 'OPERATOR' THEN 'dba_operator (dba_reader 포함)' ELSE 'dba_reader' END, format('GRANT %I TO %I', CASE v_role WHEN 'OPERATOR' THEN 'dba_operator' ELSE 'dba_reader' END, p_login_name))
  ) AS x(ord, operator_only, obj, act, det, cmd)
  WHERE  v_role = 'OPERATOR' OR NOT x.operator_only
  ORDER  BY x.ord;

  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_sec_grant_access', p_execute);
END;
$$;
