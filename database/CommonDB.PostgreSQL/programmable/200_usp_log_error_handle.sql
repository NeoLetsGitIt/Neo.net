-- [System] 오류를 log_error 에 남기고 로그 ID 를 돌려준다   (SQL Server: dbo.uspLogErrorHandle)
--   PL/pgSQL 의 EXCEPTION 절에서 GET STACKED DIAGNOSTICS 로 얻은 값을 넘긴다.
--   ※ SQL Server 판과 달리 오류를 다시 던지지 않는다. PostgreSQL 은 예외가 트랜잭션 밖까지 나가면 이 로그도 함께 되돌린다.
--     → 로그를 남기려면 예외를 삼키고 정상 종료하거나(배치), 앱에서 남긴다. 다시 던질 때는 메시지에 ' @RootLogID:n' 을 붙이면
--       바깥에서 이 함수를 다시 부를 때 같은 root_error_log_id 로 묶인다.
CREATE OR REPLACE FUNCTION usp_log_error_handle(
  p_sql_state  text,
  p_message    text,
  p_procedure  text DEFAULT NULL,
  p_detail     text DEFAULT NULL,
  p_context    text DEFAULT NULL
)
RETURNS bigint
LANGUAGE plpgsql
AS $$
DECLARE
  v_root  bigint := substring(p_message FROM '@RootLogID:([0-9]{1,18})')::bigint;
  v_id    bigint;
BEGIN
  IF p_sql_state IS NULL THEN
    RETURN 0;   -- 남길 오류가 없다
  END IF;

  INSERT INTO log_error (sql_state, error_procedure, error_message, error_detail, error_context, root_error_log_id)
  VALUES (left(p_sql_state, 5),
          coalesce(p_procedure, substring(p_context FROM 'function ([^\s(]+)')),
          coalesce(p_message, ''), nullif(p_detail, ''), p_context, v_root)
  RETURNING error_log_id INTO v_id;

  IF v_root IS NULL THEN
    UPDATE log_error SET root_error_log_id = v_id WHERE error_log_id = v_id;
  END IF;

  RAISE WARNING '[%] % @RootLogID:%', coalesce(p_procedure, '-'), p_message, coalesce(v_root, v_id);
  RETURN v_id;
END;
$$;

/* TEST CODE
DO $t$
DECLARE s text; m text; c text;
BEGIN
  PERFORM 1/0;
EXCEPTION WHEN OTHERS THEN
  GET STACKED DIAGNOSTICS s = RETURNED_SQLSTATE, m = MESSAGE_TEXT, c = PG_EXCEPTION_CONTEXT;
  PERFORM usp_log_error_handle(s, m, 'test', NULL, c);
END $t$;
*/