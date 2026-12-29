-- [Maintenance] 다른 이름의 DB 로 복원 · 복원 시험   (SQL Server: dbo.uspMaintRestore / dbo.uspMaintRestoreTest)
--   PostgreSQL 에는 복원 SQL 이 없다. 서버 밖에서 실행할 명령(createdb / pg_restore / pg_amcheck / dropdb)을 만들어 MANUAL 로 돌려준다.
--     usp_maint_restore      : 백업 파일(pg_dump --format=custom)을 새 DB 로 복원한다. ★ 원본을 덮어쓰지 않는다. 대상 DB 가 이미 있으면 거절한다.
--     usp_maint_restore_test : DB 마다 기록된 마지막 백업(usp_maint_backup 의 p_record)을 '{DB}_restore_test' 로 복원하고, 손상을 검사하고, 성공하면 기록한 뒤 지운다.
--   명령은 순서대로 실행한다. 복원 시험은 && 로 이으므로 cmd 나 bash 에서 실행한다. 원본과 같은 크기의 디스크를 쓴다.
--   특정 시점 복원은 만들지 않는다. pg_dump 로는 할 수 없고, pg_basebackup 과 보관된 WAL 로 서버 전체를 따로 띄워야 한다.
--   비밀번호는 명령에 넣지 않는다 (pgpass.conf 또는 PGPASSWORD).   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_maint_restore_queue(
  p_source  text,
  p_file    text,
  p_target  text,
  p_test    boolean
)
RETURNS void
LANGUAGE plpgsql
AS $$
DECLARE
  v_conn     text := format('-h %s -p %s -U "%s"', coalesce(host(inet_server_addr()), 'localhost'), current_setting('port'), session_user);
  v_restore  text := format('pg_restore %s --exit-on-error --dbname="%s" "%s"', v_conn, p_target, p_file);
BEGIN
  IF p_file ~ '["`$%\r\n]' OR p_target ~ '["`$%\r\n]' THEN
    RAISE EXCEPTION '파일 경로나 DB 이름에 명령으로 쓸 수 없는 글자가 있습니다: %, %', p_file, p_target USING ERRCODE = 'CF002';
  END IF;
  IF length(p_target) > 63 OR octet_length(p_target) > 63 THEN
    RAISE EXCEPTION '대상 DB 이름이 63바이트보다 깁니다: %', p_target USING ERRCODE = 'CF002';
  END IF;
  IF EXISTS (SELECT 1 FROM pg_database AS d WHERE d.datname = p_target) THEN
    RAISE EXCEPTION '대상 DB 가 이미 있습니다: %. 덮어쓰지 않습니다.', p_target USING ERRCODE = 'CF002';
  END IF;

  INSERT INTO tmp_maint_queue (database_name, object_name, action, detail, command, manual)
  VALUES (p_source, p_target, 'CREATE_DATABASE', NULL, format('createdb %s --template=template0 "%s"', v_conn, p_target), true);
  IF p_test THEN
    INSERT INTO tmp_maint_queue (database_name, object_name, action, detail, command, manual)
    VALUES (p_source, p_file, 'RESTORE_TEST', '복원 → 손상 검사 → 기록. 중간에 실패하면 기록하지 않는다',
            format('%s && pg_amcheck %s --install-missing "%s" && psql %s -d "%s" -c "SELECT usp_maint_record(''RESTORE_TEST'', %L, %L)"', v_restore, v_conn, p_target, v_conn, current_database(), p_source, p_file), true),
           (p_source, p_target, 'DROP_DATABASE', '앞 명령이 실패했어도 실행한다', format('dropdb %s --if-exists "%s"', v_conn, p_target), true);
  ELSE
    INSERT INTO tmp_maint_queue (database_name, object_name, action, detail, command, manual)
    VALUES (p_source, p_file, 'RESTORE', '첫 오류에서 멈춘다. 실패하면 대상 DB 를 지우고 다시 한다', v_restore, true);
  END IF;
END;
$$;

CREATE OR REPLACE FUNCTION usp_maint_restore(
  p_dump_file        text,                       -- 백업 파일. 명령을 실행하는 컴퓨터의 경로
  p_target_database  text,                       -- 새로 만들 DB 이름
  p_execute          boolean DEFAULT false
)
RETURNS TABLE (
  seq integer, database_name text, object_name text, action text, status text,
  duration_ms bigint, detail text, command text, error_message text
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
BEGIN
  IF coalesce(btrim(p_dump_file), '') = '' OR coalesce(btrim(p_target_database), '') = '' THEN
    RAISE EXCEPTION 'p_dump_file 과 p_target_database 가 필요합니다.' USING ERRCODE = 'CF002';
  END IF;
  PERFORM usp_maint_queue_create();
  PERFORM usp_maint_restore_queue(p_target_database, p_dump_file, p_target_database, false);
  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_maint_restore', p_execute);
END;
$$;

CREATE OR REPLACE FUNCTION usp_maint_restore_test(
  p_databases  text    DEFAULT 'USER_DATABASES',  -- 이름 · LIKE 패턴 · USER_DATABASES (usp_maint_database_list 와 같은 형식)
  p_execute    boolean DEFAULT false
)
RETURNS TABLE (
  seq integer, database_name text, object_name text, action text, status text,
  duration_ms bigint, detail text, command text, error_message text
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_count  integer := 0;
  d        record;
BEGIN
  PERFORM usp_maint_queue_create();
  FOR d IN
    SELECT l.database_name, b.object_name AS file
    FROM   usp_maint_database_list(p_databases) AS l
    LEFT JOIN LATERAL (SELECT m.object_name FROM log_maintenance AS m WHERE m.action = 'BACKUP_FULL' AND m.status = 'SUCCESS' AND m.database_name = l.database_name
                       ORDER BY m.maintenance_log_id DESC LIMIT 1) AS b ON true
    WHERE  NOT l.is_system AND l.database_name NOT LIKE '%\_restore\_test'
  LOOP
    v_count := v_count + 1;
    IF d.file IS NULL THEN
      INSERT INTO tmp_maint_queue (database_name, action, detail) VALUES (d.database_name, 'RESTORE_TEST', '백업 기록 없음 - usp_maint_backup 이 만든 명령으로 먼저 백업한다');
    ELSE
      PERFORM usp_maint_restore_queue(d.database_name, d.file, d.database_name || '_restore_test', true);
    END IF;
  END LOOP;
  IF v_count = 0 THEN
    RAISE EXCEPTION '대상 DB 가 없습니다 (시스템 DB 는 제외): %', p_databases USING ERRCODE = 'CF002';
  END IF;
  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_maint_restore_test', p_execute);
END;
$$;
