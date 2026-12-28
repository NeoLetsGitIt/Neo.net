-- [Performance] 무해한(idle) 대기인가   (SQL Server: dbo.ufnPerfIgnoredWaitTypes)
--   이 엔진의 함수는 표를 돌려줄 수 없어서 대기 이름을 받아 TRUE / FALSE 를 돌려준다. idle = 다음 명령을 기다리는 연결.
DROP FUNCTION IF EXISTS ufn_perf_ignored_wait_types;

DELIMITER //
CREATE FUNCTION ufn_perf_ignored_wait_types(p_event_name VARCHAR(128))
RETURNS BOOLEAN
DETERMINISTIC
NO SQL
BEGIN
  RETURN p_event_name = 'idle' OR p_event_name LIKE 'wait/synch/cond/%' OR p_event_name LIKE 'wait/io/socket/%/server_%' OR p_event_name LIKE 'wait/lock/table/sql/handler';
END//

DELIMITER ;