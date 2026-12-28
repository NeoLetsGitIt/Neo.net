-- [System] 오류 정보를 메시지로 출력   (SQL Server: dbo.uspLogErrorPrint)
--   PostgreSQL 에는 ERROR_NUMBER() 처럼 다른 함수에서 읽는 오류 정보가 없어 값을 인자로 받는다.
CREATE OR REPLACE FUNCTION usp_log_error_print(
  p_sql_state  text,
  p_message    text,
  p_procedure  text DEFAULT NULL,
  p_context    text DEFAULT NULL
)
RETURNS void
LANGUAGE plpgsql
AS $$
BEGIN
  RAISE NOTICE 'Error %, Procedure %, Context %', p_sql_state, coalesce(p_procedure, '-'), coalesce(p_context, '-');
  RAISE NOTICE '%', p_message;
END;
$$;