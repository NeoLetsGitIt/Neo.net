-- [System] DDL 변경을 log_database 에 남기는 이벤트 트리거   (SQL Server: tr_LogDatabaseDDL)
--   만들기 · 바꾸기는 ddl_command_end, 삭제는 sql_drop 에서 받는다. 임시 객체와 확장이 만드는 객체는 남기지 않는다.
--   이벤트 트리거는 슈퍼유저만 만들 수 있다. 권한이 없으면 알림만 남기고 건너뛴다 (배포는 계속).
--   끄기: ALTER EVENT TRIGGER tr_log_database_ddl DISABLE;  (tr_log_database_ddl_drop 도)
CREATE OR REPLACE FUNCTION tr_fn_log_database_ddl()
RETURNS event_trigger
LANGUAGE plpgsql
SECURITY DEFINER
SET search_path = public, pg_temp
AS $$
DECLARE
  -- 비밀번호 리터럴은 남기지 않는다 (CREATE SUBSCRIPTION / USER MAPPING 등)
  v_sql  text := regexp_replace(coalesce(current_query(), ''), '(password\s*=?\s*)(''[^'']*''|[^\s'']+)', '\1***', 'gi');
BEGIN
  IF tg_event = 'sql_drop' THEN
    INSERT INTO log_database (database_user, event, object_type, schema_name, object_name, tsql)
    SELECT session_user, tg_tag, d.object_type, d.schema_name, d.object_identity, v_sql
    FROM   pg_event_trigger_dropped_objects() AS d
    WHERE  d.original AND NOT d.is_temporary;
  ELSE
    INSERT INTO log_database (database_user, event, object_type, schema_name, object_name, tsql)
    SELECT DISTINCT session_user, c.command_tag, c.object_type, c.schema_name, c.object_identity, v_sql
    FROM   pg_event_trigger_ddl_commands() AS c
    WHERE  NOT c.in_extension
    AND    c.schema_name IS DISTINCT FROM 'pg_temp';
  END IF;
END;
$$;

DO $do$
BEGIN
  CREATE EVENT TRIGGER tr_log_database_ddl ON ddl_command_end EXECUTE FUNCTION tr_fn_log_database_ddl();
  CREATE EVENT TRIGGER tr_log_database_ddl_drop ON sql_drop EXECUTE FUNCTION tr_fn_log_database_ddl();
EXCEPTION WHEN insufficient_privilege THEN
  RAISE NOTICE 'DDL 로그 이벤트 트리거를 만들 권한이 없어 건너뜁니다 (슈퍼유저 필요).';
END
$do$;
