-- [Performance] 인스턴스 구성 / 위험 설정   (SQL Server: dbo.uspPerfInstanceConfig)
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_instance_config('ALL');
DROP PROCEDURE IF EXISTS usp_perf_instance_config;

DELIMITER //
CREATE PROCEDURE usp_perf_instance_config(
  IN p_section  VARCHAR(100)   -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
)
BEGIN
  BEGIN
  DECLARE v_error  TEXT;
  DECLARE CONTINUE HANDLER FOR SQLEXCEPTION
  BEGIN
    GET DIAGNOSTICS CONDITION 1 v_error = MESSAGE_TEXT;
    SELECT v_error AS error;
  END;

  IF ufn_perf_section_enabled(p_section, 'A') THEN
    SELECT 'A' AS section, '인스턴스 개요' AS title;
    SELECT @@hostname AS host_name, @@version AS version, @@version_comment AS version_comment, @@version_compile_os AS os, @@version_compile_machine AS machine, @@port AS port,
           NOW() - INTERVAL ufn_perf_status('Uptime') SECOND AS started_at, ROUND(ufn_perf_status('Uptime') / 86400, 1) AS uptime_days, @@datadir AS data_dir, @@time_zone AS time_zone, @@system_time_zone AS system_time_zone;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, '주요 서버 설정' AS title;
    SELECT v.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value
    FROM   performance_schema.global_variables AS v
    WHERE  v.VARIABLE_NAME IN ('innodb_buffer_pool_size', 'innodb_buffer_pool_instances', 'innodb_redo_log_capacity', 'innodb_log_file_size', 'innodb_log_buffer_size', 'innodb_flush_log_at_trx_commit', 'innodb_flush_method', 'innodb_io_capacity',
                               'innodb_io_capacity_max', 'sync_binlog', 'log_bin', 'binlog_format', 'max_connections', 'thread_cache_size', 'table_open_cache', 'tmp_table_size', 'max_heap_table_size', 'temptable_max_ram', 'sort_buffer_size',
                               'join_buffer_size', 'read_rnd_buffer_size', 'performance_schema', 'slow_query_log', 'long_query_time', 'sql_mode', 'transaction_isolation', 'tx_isolation', 'innodb_lock_wait_timeout', 'innodb_deadlock_detect', 'event_scheduler', 'query_cache_type')
    ORDER  BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, 'DB 옵션' AS title;
    SELECT s.SCHEMA_NAME AS database_name, s.DEFAULT_CHARACTER_SET_NAME AS charset, s.DEFAULT_COLLATION_NAME AS collation_name,
           (SELECT COUNT(*) FROM information_schema.TABLES AS t WHERE t.TABLE_SCHEMA = s.SCHEMA_NAME AND t.TABLE_TYPE = 'BASE TABLE') AS tables,
           (SELECT ROUND(SUM(t.DATA_LENGTH + t.INDEX_LENGTH) / 1048576, 1) FROM information_schema.TABLES AS t WHERE t.TABLE_SCHEMA = s.SCHEMA_NAME) AS size_mb
    FROM   information_schema.SCHEMATA AS s
    WHERE  s.SCHEMA_NAME NOT IN ('information_schema', 'performance_schema')
    ORDER  BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D') THEN
    SELECT 'D' AS section, '테이블스페이스 상위 30' AS title;
    SELECT t.NAME AS name, t.SPACE_TYPE AS space_type, ROUND(t.FILE_SIZE / 1048576, 1) AS file_mb, ROUND(t.ALLOCATED_SIZE / 1048576, 1) AS allocated_mb, t.ENCRYPTION AS encryption, t.STATE AS state
    FROM   information_schema.INNODB_TABLESPACES AS t ORDER BY t.FILE_SIZE DESC LIMIT 30;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, '임시 공간 설정' AS title;
    SELECT v.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value FROM performance_schema.global_variables AS v WHERE v.VARIABLE_NAME IN ('tmpdir', 'innodb_tmpdir', 'innodb_temp_data_file_path', 'innodb_temp_tablespaces_dir', 'internal_tmp_mem_storage_engine', 'tmp_table_size', 'max_heap_table_size', 'temptable_max_ram', 'temptable_max_mmap') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'F') THEN
    SELECT 'F' AS section, '기본값에서 바꾼 설정' AS title;
    SELECT i.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value, i.VARIABLE_SOURCE AS source, i.VARIABLE_PATH AS path, i.SET_TIME AS set_time, i.SET_USER AS set_user
    FROM   performance_schema.variables_info AS i JOIN performance_schema.global_variables AS v ON v.VARIABLE_NAME = i.VARIABLE_NAME
    WHERE  i.VARIABLE_SOURCE <> 'COMPILED' ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'G') THEN
    SELECT 'G' AS section, '배경 스레드' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT t.NAME AS name, COUNT(*) AS threads FROM performance_schema.threads AS t WHERE t.TYPE = 'BACKGROUND' GROUP BY t.NAME ORDER BY 2 DESC, 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 위험 설정 판정 (행이 나오면 검토 대상)' AS title;
    SELECT x.* FROM (
      SELECT 'innodb_flush_log_at_trx_commit' AS name, CAST(@@innodb_flush_log_at_trx_commit AS CHAR) AS value, '1 이 아니면 전원이 나갈 때 최근 커밋을 잃는다' AS reason, @@innodb_flush_log_at_trx_commit <> 1 AS bad
      UNION ALL SELECT 'sync_binlog', CAST(@@sync_binlog AS CHAR), '1 이 아니면 전원이 나갈 때 binlog 와 데이터가 어긋난다', @@log_bin AND @@sync_binlog <> 1
      UNION ALL SELECT 'innodb_buffer_pool_size', CAST(@@innodb_buffer_pool_size AS CHAR), '기본값(128MB) 이하 - 데이터 크기에 맞춰 늘린다', @@innodb_buffer_pool_size <= 134217728
      UNION ALL SELECT 'performance_schema', CAST(@@performance_schema AS CHAR), '꺼져 있으면 문장 · 대기 통계가 없다', NOT @@performance_schema
      UNION ALL SELECT 'slow_query_log', CAST(@@slow_query_log AS CHAR), '느린 쿼리 로그가 꺼짐', NOT @@slow_query_log
      UNION ALL SELECT 'max_connections', CAST(@@max_connections AS CHAR), '지금까지 최대 연결이 한도의 80% 이상', ufn_perf_status('Max_used_connections') >= @@max_connections * 0.8
      UNION ALL SELECT 'sql_mode', @@global.sql_mode, 'STRICT_TRANS_TABLES 가 없으면 잘린 값이 경고만 내고 저장된다', @@global.sql_mode NOT LIKE '%STRICT%'
      UNION ALL SELECT 'local_infile', CAST(@@local_infile AS CHAR), '클라이언트 파일을 읽어 올릴 수 있다 (안 쓰면 끈다)', @@local_infile
    ) AS x WHERE x.bad;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2-1' AS section, 'DRILL: 메모리 모델' AS title;
    SELECT ROUND(@@innodb_buffer_pool_size / 1048576) AS buffer_pool_mb, ROUND(@@key_buffer_size / 1048576) AS key_buffer_mb, ROUND(@@innodb_log_buffer_size / 1048576) AS log_buffer_mb,
           ROUND((@@sort_buffer_size + @@join_buffer_size + @@read_buffer_size + @@read_rnd_buffer_size + @@thread_stack) / 1048576, 1) AS per_connection_max_mb,
           ROUND(@@max_connections * (@@sort_buffer_size + @@join_buffer_size + @@read_buffer_size + @@read_rnd_buffer_size + @@thread_stack) / 1048576) AS all_connections_max_mb;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2-2' AS section, 'DRILL: 켜진 플러그인' AS title;
    SELECT p.PLUGIN_NAME AS name, p.PLUGIN_TYPE AS plugin_type, p.PLUGIN_VERSION AS version, p.PLUGIN_LIBRARY AS library FROM information_schema.PLUGINS AS p WHERE p.PLUGIN_STATUS = 'ACTIVE' AND p.PLUGIN_LIBRARY IS NOT NULL ORDER BY 2, 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 저장된 설정과 지금 값이 다른 것 (재시작 필요)' AS title;
    SELECT p.VARIABLE_NAME AS name, p.VARIABLE_VALUE AS persisted, v.VARIABLE_VALUE AS running FROM performance_schema.persisted_variables AS p JOIN performance_schema.global_variables AS v ON v.VARIABLE_NAME = p.VARIABLE_NAME WHERE v.VARIABLE_VALUE <> p.VARIABLE_VALUE;
  END IF;
  END;
END//

DELIMITER ;