-- [Performance] 메모리   (SQL Server: dbo.uspPerfMemory)
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_memory('ALL', NULL, NULL);
DROP PROCEDURE IF EXISTS usp_perf_memory;

DELIMITER //
CREATE PROCEDURE usp_perf_memory(
  IN p_section          VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_hot_table_count  INT,           -- [D2] 활동 상위 몇 개 테이블 (NULL = 10)
  IN p_table_filter     VARCHAR(200)   -- [D2] 'db.table' LIKE 패턴
)
BEGIN
  DECLARE v_top  INT DEFAULT COALESCE(p_hot_table_count, 10);
  BEGIN
  DECLARE v_error  TEXT;
  DECLARE CONTINUE HANDLER FOR SQLEXCEPTION
  BEGIN
    GET DIAGNOSTICS CONDITION 1 v_error = MESSAGE_TEXT;
    SELECT v_error AS error;
  END;

  IF ufn_perf_section_enabled(p_section, 'A') THEN
    SELECT 'A' AS section, '메모리 설정' AS title;
    SELECT v.VARIABLE_NAME AS name, v.VARIABLE_VALUE AS value FROM performance_schema.global_variables AS v WHERE v.VARIABLE_NAME IN ('innodb_buffer_pool_size', 'innodb_buffer_pool_instances', 'innodb_buffer_pool_chunk_size', 'key_buffer_size', 'sort_buffer_size', 'join_buffer_size', 'tmp_table_size', 'temptable_max_ram', 'table_open_cache', 'table_definition_cache', 'query_cache_size') ORDER BY 1;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, '버퍼 풀 적중률 (OLTP 는 99% 이상이 보통)' AS title;
    SELECT ROUND(100 * (1 - ufn_perf_status('Innodb_buffer_pool_reads') / NULLIF(ufn_perf_status('Innodb_buffer_pool_read_requests'), 0)), 3) AS hit_pct, ufn_perf_status('Innodb_buffer_pool_reads') AS disk_reads, ufn_perf_status('Innodb_buffer_pool_pages_total') AS pages_total, ufn_perf_status('Innodb_buffer_pool_pages_free') AS pages_free, ufn_perf_status('Innodb_buffer_pool_pages_dirty') AS pages_dirty;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '메모리 사용처 상위 15' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT m.EVENT_NAME AS name, ROUND(m.CURRENT_NUMBER_OF_BYTES_USED / 1048576, 1) AS current_mb, ROUND(m.HIGH_NUMBER_OF_BYTES_USED / 1048576, 1) AS high_mb FROM performance_schema.memory_summary_global_by_event_name AS m ORDER BY m.CURRENT_NUMBER_OF_BYTES_USED DESC LIMIT 15;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D') THEN
    SELECT 'D' AS section, '버퍼 풀 상태' AS title;
    SELECT b.POOL_ID AS pool_id, b.POOL_SIZE AS pages, b.FREE_BUFFERS AS free_pages, b.DATABASE_PAGES AS data_pages, b.OLD_DATABASE_PAGES AS old_pages, b.MODIFIED_DATABASE_PAGES AS dirty_pages, b.PAGES_MADE_YOUNG AS made_young, b.PAGES_NOT_MADE_YOUNG AS not_made_young, b.READ_AHEAD_EVICTED_RATE AS read_ahead_evicted_rate FROM information_schema.INNODB_BUFFER_POOL_STATS AS b;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, '디스크로 넘친 임시 테이블 · 정렬' AS title;
    SELECT ufn_perf_status('Created_tmp_tables') AS tmp_tables, ufn_perf_status('Created_tmp_disk_tables') AS tmp_disk_tables, ROUND(100 * ufn_perf_status('Created_tmp_disk_tables') / NULLIF(ufn_perf_status('Created_tmp_tables'), 0), 1) AS disk_pct, ufn_perf_status('Sort_merge_passes') AS sort_merge_passes, ufn_perf_status('Created_tmp_files') AS tmp_files;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'F') THEN
    SELECT 'F' AS section, '버퍼 부족 신호' AS title;
    SELECT ufn_perf_status('Innodb_buffer_pool_wait_free') AS wait_free, ufn_perf_status('Innodb_log_waits') AS log_buffer_waits, ufn_perf_status('Open_tables') AS open_tables, ufn_perf_status('Opened_tables') AS opened_tables, ufn_perf_status('Table_open_cache_overflows') AS table_cache_overflows;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 테이블별 버퍼 점유 상위 25 (버퍼 풀을 전부 훑는다 - 운영 서버에서는 한가할 때)' AS title;
    SELECT b.TABLE_NAME AS table_name, COUNT(*) AS pages, ROUND(COUNT(*) * @@innodb_page_size / 1048576, 1) AS mb, SUM(b.NUMBER_RECORDS) AS records FROM information_schema.INNODB_BUFFER_PAGE AS b WHERE b.TABLE_NAME IS NOT NULL GROUP BY b.TABLE_NAME ORDER BY 2 DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 활동 상위 테이블의 I/O' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT t.OBJECT_SCHEMA AS db, t.OBJECT_NAME AS table_name, t.COUNT_READ AS read_count, t.COUNT_WRITE AS write_count, ROUND(t.SUM_TIMER_WAIT / 1e9, 1) AS total_ms FROM performance_schema.table_io_waits_summary_by_table AS t WHERE t.OBJECT_SCHEMA NOT IN ('mysql', 'sys', 'performance_schema') AND (p_table_filter IS NULL OR CONCAT(t.OBJECT_SCHEMA, '.', t.OBJECT_NAME) LIKE p_table_filter) ORDER BY t.COUNT_STAR DESC LIMIT v_top;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 임시 테이블을 디스크에 만든 문장' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT d.SCHEMA_NAME AS db, d.COUNT_STAR AS execs, d.SUM_CREATED_TMP_DISK_TABLES AS tmp_disk_tables, d.SUM_CREATED_TMP_TABLES AS tmp_tables, d.SUM_SORT_MERGE_PASSES AS sort_merge_passes, LEFT(d.DIGEST_TEXT, 500) AS query FROM performance_schema.events_statements_summary_by_digest AS d WHERE d.SUM_CREATED_TMP_DISK_TABLES > 0 OR d.SUM_SORT_MERGE_PASSES > 0 ORDER BY d.SUM_CREATED_TMP_DISK_TABLES DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D4') THEN
    SELECT 'D4' AS section, 'DRILL: 준비된 문장이 쓰는 자원' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT p.OWNER_THREAD_ID AS thread_id, p.STATEMENT_NAME AS name, p.COUNT_EXECUTE AS execs, p.COUNT_REPREPARE AS reprepares, LEFT(p.SQL_TEXT, 300) AS query FROM performance_schema.prepared_statements_instances AS p ORDER BY p.SUM_TIMER_EXECUTE DESC LIMIT 20;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D5') THEN
    SELECT 'D5' AS section, 'DRILL: 스레드별 메모리 상위 15' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT t.PROCESSLIST_ID AS id, t.NAME AS thread_name, t.PROCESSLIST_USER AS user, ROUND(SUM(m.CURRENT_NUMBER_OF_BYTES_USED) / 1048576, 2) AS current_mb FROM performance_schema.memory_summary_by_thread_by_event_name AS m JOIN performance_schema.threads AS t ON t.THREAD_ID = m.THREAD_ID GROUP BY t.THREAD_ID, t.PROCESSLIST_ID, t.NAME, t.PROCESSLIST_USER ORDER BY 4 DESC LIMIT 15;
  END IF;
  END;
END//

DELIMITER ;