-- [Maintenance] 백업 명령 만들기 (FULL / DIFF / LOG)   (SQL Server: dbo.uspMaintBackup)
--   PostgreSQL 에는 백업 SQL 이 없다. 서버 밖에서 실행할 명령(pg_dump / pg_basebackup)을 만들어 MANUAL 로 돌려준다.
--     FULL : DB 마다 pg_dump --format=custom → {p_directory}/{DB}/{DB}_FULL_{시각}.dump,  p_verify 면 pg_restore --list 도
--     DIFF : 서버 전체의 증분 백업 pg_basebackup --incremental (17+, summarize_wal = on, 기준 전체 백업의 backup_manifest 필요)
--     LOG  : pg_switch_wal() 로 지금까지의 WAL 을 보관소로 넘긴다. 이것만 p_execute = true 로 실행된다 (archive_mode = on 필요)
--   p_record : pg_dump 가 성공하면 usp_maint_record 로 기록한다 (마지막 백업 점검과 복원 시험이 이 기록을 쓴다). 명령을 && 로 이으므로 cmd 나 bash 에서 실행한다
--              (Windows PowerShell 5 는 && 를 모른다 → false 로 만들거나 cmd 를 쓴다).
--   비밀번호는 명령에 넣지 않는다 (pgpass.conf 또는 PGPASSWORD).
--   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_maint_backup(
  p_databases            text    DEFAULT NULL,
  p_backup_type          text    DEFAULT 'FULL',
  p_directory            text    DEFAULT NULL,      -- FULL / DIFF 에 필요. 명령을 실행하는 컴퓨터의 경로
  p_sub_directory_per_db boolean DEFAULT true,
  p_compress             boolean DEFAULT NULL,      -- NULL = pg_dump 기본값, true = 최대 압축, false = 압축 안 함
  p_verify               boolean DEFAULT false,
  p_record               boolean DEFAULT true,       -- 성공하면 log_maintenance 에 기록
  p_execute              boolean DEFAULT false
)
RETURNS TABLE (
  seq integer, database_name text, object_name text, action text, status text,
  duration_ms bigint, detail text, command text, error_message text
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_type   text := upper(p_backup_type);
  v_dir    text := rtrim(btrim(coalesce(p_directory, '')), '/\');
  v_stamp  text := to_char(clock_timestamp(), 'YYYYMMDD_HH24MISS');
  v_conn   text := format('-h %s -p %s -U "%s"', coalesce(host(inet_server_addr()), 'localhost'), current_setting('port'), session_user);
  v_file   text;
  v_path   text;
  v_seq    integer;
  v_count  integer := 0;
  d        record;
BEGIN
  IF v_type IS NULL OR v_type NOT IN ('FULL', 'DIFF', 'LOG') OR (v_type <> 'LOG' AND v_dir = '') THEN
    RAISE EXCEPTION '인자가 잘못되었습니다. p_backup_type = FULL/DIFF/LOG, FULL/DIFF 는 p_directory 필요' USING ERRCODE = 'CF002';
  END IF;
  IF v_dir ~ '["`$%\r\n]' THEN
    RAISE EXCEPTION 'p_directory 에 쓸 수 없는 글자가 있습니다: %', p_directory USING ERRCODE = 'CF002';
  END IF;

  PERFORM usp_maint_queue_create();

  IF v_type = 'LOG' THEN
    INSERT INTO tmp_maint_queue (database_name, object_name, action, detail, command)
    SELECT '(서버 전체)', 'WAL', 'BACKUP_LOG',
           format('archive_mode = %s%s', current_setting('archive_mode'),
                  CASE WHEN current_setting('archive_mode') = 'off' THEN ' - WAL 보관이 꺼져 있어 로그 백업을 할 수 없음' ELSE '' END),
           CASE WHEN current_setting('archive_mode') <> 'off' THEN 'SELECT pg_switch_wal()' END;
  ELSIF v_type = 'DIFF' THEN
    INSERT INTO tmp_maint_queue (database_name, object_name, action, detail, command, manual)
    SELECT '(서버 전체)', v_dir || '/DIFF_' || v_stamp, 'BACKUP_DIFF',
           CASE WHEN current_setting('server_version_num')::int < 170000 THEN '증분 백업은 PostgreSQL 17 이상'
                WHEN current_setting('summarize_wal', true) IS DISTINCT FROM 'on' THEN 'summarize_wal = on 이 필요함 (기준 백업보다 먼저 켜야 한다)'
                ELSE '기준 전체 백업(pg_basebackup)의 backup_manifest 경로를 <기준 백업> 에 넣는다' END,
           CASE WHEN current_setting('server_version_num')::int >= 170000 AND current_setting('summarize_wal', true) = 'on'
                THEN format('pg_basebackup %s --incremental="<기준 백업>/backup_manifest" -D "%s/DIFF_%s" --checkpoint=fast', v_conn, v_dir, v_stamp) END,
           true;
  ELSE
    FOR d IN SELECT l.* FROM usp_maint_database_list(p_databases) AS l LOOP
      v_count := v_count + 1;
      v_file := regexp_replace(d.database_name, '[\\/:*?"<>|`$%\s]', '_', 'g');
      v_path := v_dir || CASE WHEN p_sub_directory_per_db THEN '/' || v_file ELSE '' END;

      INSERT INTO tmp_maint_queue (database_name, object_name, action, command, manual)
      VALUES (d.database_name, v_path, 'MKDIR', format('mkdir "%s"', v_path), true);

      IF d.database_name ~ '["`$%]' THEN
        INSERT INTO tmp_maint_queue (database_name, action, detail) VALUES (d.database_name, 'BACKUP_FULL', 'DB 이름에 명령으로 쓸 수 없는 글자가 있음');
        CONTINUE;
      END IF;

      INSERT INTO tmp_maint_queue (database_name, object_name, action, detail, command, manual)
      VALUES (d.database_name, format('%s/%s_FULL_%s.dump', v_path, v_file, v_stamp), 'BACKUP_FULL',
              'DB 크기 ' || coalesce(pg_size_pretty(d.size_bytes), '?'),
              format('pg_dump %s --format=custom%s --file="%s/%s_FULL_%s.dump" "%s"%s', v_conn,
                     CASE WHEN p_compress THEN ' --compress=9' WHEN NOT p_compress THEN ' --compress=0' ELSE '' END,
                     v_path, v_file, v_stamp, d.database_name,
                     CASE WHEN p_record THEN format(' && psql %s -d "%s" -c "SELECT usp_maint_record(''BACKUP_FULL'', %L, %L)"', v_conn, current_database(), d.database_name,
                                                    format('%s/%s_FULL_%s.dump', v_path, v_file, v_stamp)) ELSE '' END), true)
      RETURNING seq INTO v_seq;

      IF p_verify THEN
        INSERT INTO tmp_maint_queue (database_name, object_name, action, command, manual, depends_on)
        SELECT d.database_name, q.object_name, 'VERIFY', format('pg_restore --list "%s"', q.object_name), true, v_seq
        FROM   tmp_maint_queue AS q WHERE q.seq = v_seq;
      END IF;
    END LOOP;
    IF v_count = 0 THEN
      RAISE EXCEPTION '대상 DB 가 없습니다: %', p_databases USING ERRCODE = 'CF002';
    END IF;
  END IF;

  RETURN QUERY SELECT * FROM usp_maint_run_queue('usp_maint_backup', p_execute);
END;
$$;