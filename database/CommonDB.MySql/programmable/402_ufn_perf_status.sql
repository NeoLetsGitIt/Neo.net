-- [Performance] 서버 상태 값 하나 (숫자). 없는 이름이면 NULL
--   performance_schema.global_status 에는 Com_* 가 없어서 문장 종류별 요약에서 가져온다.
DROP FUNCTION IF EXISTS ufn_perf_status;

DELIMITER //
CREATE FUNCTION ufn_perf_status(p_name VARCHAR(64))
RETURNS DECIMAL(30,2)
READS SQL DATA
BEGIN
  RETURN (SELECT CAST(s.VARIABLE_VALUE AS DECIMAL(30,2)) FROM (SELECT g.VARIABLE_NAME, g.VARIABLE_VALUE FROM performance_schema.global_status AS g
    UNION ALL SELECT CONCAT('Com_', CASE e.EVENT_NAME WHEN 'statement/com/Prepare' THEN 'stmt_prepare' WHEN 'statement/com/Execute' THEN 'stmt_execute' ELSE SUBSTRING(e.EVENT_NAME, 15) END), e.COUNT_STAR
    FROM performance_schema.events_statements_summary_global_by_event_name AS e WHERE e.EVENT_NAME LIKE 'statement/sql/%' OR e.EVENT_NAME IN ('statement/com/Prepare', 'statement/com/Execute')) AS s WHERE s.VARIABLE_NAME = p_name);
END//

DELIMITER ;