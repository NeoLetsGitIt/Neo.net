DELIMITER //
-- [Maintenance] 백업 명령 만들기 (FULL / DIFF / LOG)   (SQL Server: dbo.uspMaintBackup)
--   백업 SQL 이 없다. 서버 밖에서 실행할 명령을 만들어 MANUAL 로 돌려준다.
--     FULL : DB 마다 덤프 → {p_directory}/{DB}/{DB}_FULL_{시각}.sql  (InnoDB 는 잠그지 않는다: --single-transaction)
--     DIFF : 서버 전체의 증분 백업 mariadb-backup --incremental-basedir (기준 전체 백업 필요)
--     LOG  : FLUSH BINARY LOGS 로 새 binlog 를 시작한다. 이것만 p_execute = TRUE 로 실행된다 (log_bin = ON 필요). 뒤의 복사 명령은 MANUAL
--   비밀번호는 명령에 넣지 않는다 (--defaults-extra-file 또는 로그인 경로를 쓴다).
--   인자: NULL = 기본값 (p_databases 현재 DB, p_backup_type FULL, p_sub_directory_per_db TRUE, 나머지 FALSE)   오류: CF002 잘못된 인자
CREATE OR REPLACE PROCEDURE usp_maint_backup(
  IN p_databases             VARCHAR(2000),
  IN p_backup_type           VARCHAR(10),
  IN p_directory             VARCHAR(500),     -- 명령을 실행하는 컴퓨터의 경로
  IN p_sub_directory_per_db  BOOLEAN,
  IN p_compress              BOOLEAN,          -- TRUE = gzip 으로 압축 (명령을 실행하는 셸에 gzip 이 있어야 한다)
  IN p_execute               BOOLEAN
)
BEGIN
  DECLARE v_type   VARCHAR(10) DEFAULT UPPER(COALESCE(p_backup_type, 'FULL'));
  DECLARE v_dir    VARCHAR(500) DEFAULT TRIM(TRAILING '/' FROM TRIM(TRAILING '\\' FROM TRIM(COALESCE(p_directory, ''))));
  DECLARE v_stamp  VARCHAR(20) DEFAULT DATE_FORMAT(UTC_TIMESTAMP(), '%Y%m%d_%H%i%s');
  DECLARE v_conn   VARCHAR(300) DEFAULT CONCAT('-h ', @@hostname, ' -P ', @@port, ' -u "', SUBSTRING_INDEX(SESSION_USER(), '@', 1), '" -p');
  DECLARE v_sub    BOOLEAN DEFAULT COALESCE(p_sub_directory_per_db, TRUE);

  IF v_type NOT IN ('FULL', 'DIFF', 'LOG') OR v_dir = '' OR v_dir REGEXP '["`$%\r\n]' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_backup_type = FULL/DIFF/LOG 와 p_directory(따옴표 · $ · % 없이) 가 필요합니다.', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_maint_queue_create();

  IF v_type = 'LOG' THEN
    INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command)
    VALUES ('(서버 전체)', 'binlog', 'BACKUP_LOG', CONCAT('log_bin = ', @@log_bin, IF(@@log_bin, '', ' - binlog 가 꺼져 있어 로그 백업을 할 수 없음')), IF(@@log_bin, 'FLUSH BINARY LOGS', NULL));
    IF @@log_bin THEN
      INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command, is_manual)
      VALUES ('(서버 전체)', v_dir, 'COPY_BINLOG', '<첫 binlog> 는 지난 백업에서 마지막으로 복사한 다음 파일 (SHOW BINARY LOGS)',
              CONCAT('mariadb-binlog ', v_conn, ' --read-from-remote-server --raw --to-last-log --result-file="', v_dir, '/" <첫 binlog>'), TRUE);
    END IF;
  ELSEIF v_type = 'DIFF' THEN
    INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command, is_manual)
    VALUES ('(서버 전체)', CONCAT(v_dir, '/DIFF_', v_stamp), 'BACKUP_DIFF', '<기준 백업> 은 mariadb-backup --backup 으로 만든 전체 백업 폴더. DB 서버 컴퓨터에서 실행한다',
            CONCAT('mariadb-backup --backup --user="', SUBSTRING_INDEX(SESSION_USER(), '@', 1), '" -p --incremental-basedir="<기준 백업>" --target-dir="', v_dir, '/DIFF_', v_stamp, '"'), TRUE);
  ELSE
    CALL usp_maint_database_list(p_databases, FALSE);
    IF NOT EXISTS (SELECT 1 FROM tmp_maint_database) THEN
      SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '대상 DB 가 없습니다.', MYSQL_ERRNO = 50002;
    END IF;
    IF v_sub THEN
      INSERT INTO tmp_maint_queue (database_name, object_name, `action`, command, is_manual)
      SELECT d.database_name, CONCAT(v_dir, '/', REGEXP_REPLACE(d.database_name, '[^[:alnum:]_.-]', '_')), 'MKDIR', CONCAT('mkdir "', v_dir, '/', REGEXP_REPLACE(d.database_name, '[^[:alnum:]_.-]', '_'), '"'), TRUE
      FROM   tmp_maint_database AS d ORDER BY d.database_name;
    END IF;
    INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command, is_manual)
    SELECT x.database_name, x.path, 'BACKUP_FULL', IF(x.bad, 'DB 이름에 명령으로 쓸 수 없는 글자가 있음', NULL),
           IF(x.bad, NULL, CONCAT(
             'mariadb-dump ', v_conn, ' --single-transaction --routines --triggers --events --hex-blob --databases "', x.database_name, '"',
             IF(p_compress, CONCAT(' | gzip > "', x.path, '.gz"'), CONCAT(' --result-file="', x.path, '"')))), TRUE
    FROM  (SELECT d.database_name, d.database_name REGEXP '["`$%]' AS bad,
                  CONCAT(v_dir, IF(v_sub, CONCAT('/', REGEXP_REPLACE(d.database_name, '[^[:alnum:]_.-]', '_')), ''), '/', REGEXP_REPLACE(d.database_name, '[^[:alnum:]_.-]', '_'), '_FULL_', v_stamp, '.sql') AS path
           FROM   tmp_maint_database AS d) AS x
    ORDER  BY x.database_name;
  END IF;

  CALL usp_maint_run_queue('usp_maint_backup', p_execute, NULL, NULL);
END//
DELIMITER ;
