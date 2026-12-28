-- [Utility] 서버에 디렉터리 만들기   (SQL Server: dbo.uspCreateDirectory)
--   PostgreSQL 에는 폴더를 만드는 함수가 없어 COPY ... TO PROGRAM 'mkdir' 을 쓴다 → 슈퍼유저 또는 pg_execute_server_program 권한 필요.
--   폴더는 DB 서버 컴퓨터에, 서버 서비스 계정으로 만들어진다. 명령 삽입을 막으려고 경로에 쓸 수 있는 글자를 제한한다
--   (글자 · 숫자 · 공백 · _ - . / \ 와 드라이브 문자 뒤의 콜론).
--   이미 있으면 그대로 둔다.  오류: CF002 잘못된 경로
CREATE OR REPLACE FUNCTION usp_create_directory(p_file_path text)
RETURNS void
LANGUAGE plpgsql
AS $$
DECLARE
  v_windows  boolean := version() ~* '(windows|mingw|msvc|visual c)';
  v_path     text := rtrim(btrim(p_file_path), '/\');
  v_exists   boolean;
BEGIN
  IF v_path IS NULL OR v_path !~ '^([A-Za-z]:)?[[:alnum:] _./\\-]+$' OR v_path ~ '(^|[/\\])\.\.([/\\]|$)' OR v_path ~ '(^|[/\\])-' THEN
    RAISE EXCEPTION '경로가 잘못되었거나 쓸 수 없는 글자가 있습니다: %', p_file_path USING ERRCODE = 'CF002';
  END IF;

  SELECT s.isdir INTO v_exists FROM pg_stat_file(v_path, true) AS s;
  IF v_exists THEN
    RETURN;
  END IF;

  EXECUTE format('COPY (SELECT 1 WHERE false) TO PROGRAM %L',
                 CASE WHEN v_windows THEN format('mkdir "%s"', replace(v_path, '/', '\'))
                      ELSE format('mkdir -p "%s"', v_path) END);
END;
$$;