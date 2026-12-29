-- [Maintenance] 문장 통계 비우기   (SQL Server: dbo.uspMaintQueryStore)
--   Query Store 자리는 performance_schema 의 문장 요약(events_statements_summary_by_digest)이다. 한 문장씩 지울 수 없어서,
--   p_max_used_pct 이상 찼을 때(차면 새 문장이 '기타' 한 행에 모인다) 통째로 비운다. 비우면 usp_perf_query_store 의 누적값이 0 부터 다시 쌓인다.
--   인자: p_max_used_pct NULL = 90   오류: CF002 잘못된 인자
DROP PROCEDURE IF EXISTS usp_maint_query_store;

DELIMITER //
CREATE PROCEDURE usp_maint_query_store(
  IN p_max_used_pct  INT,     -- 통계 표가 이 비율(%) 이상 찼을 때 비운다 (NULL = 90)
  IN p_execute       BOOLEAN
)
BEGIN
  DECLARE v_used  BIGINT DEFAULT 0;

  IF p_max_used_pct NOT BETWEEN 0 AND 100 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_max_used_pct 는 0~100 입니다.', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_maint_queue_create();
  SELECT COUNT(*) INTO v_used FROM performance_schema.events_statements_summary_by_digest;
  INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command)
  VALUES ('(서버 전체)', 'events_statements_summary_by_digest', 'TRUNCATE_DIGEST',
          IF(@@performance_schema, CONCAT('문장 ', v_used, ' / ', @@performance_schema_digests_size), 'performance_schema = OFF - 문장 통계가 없음'),
          IF(@@performance_schema AND v_used > 0 AND 100.0 * v_used >= @@performance_schema_digests_size * COALESCE(p_max_used_pct, 90), 'TRUNCATE TABLE performance_schema.events_statements_summary_by_digest', NULL));
  CALL usp_maint_run_queue('usp_maint_query_store', p_execute, NULL, NULL);
END//

DELIMITER ;