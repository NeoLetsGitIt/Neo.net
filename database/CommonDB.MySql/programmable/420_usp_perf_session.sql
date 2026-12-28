-- [Performance] 세션 / 연결   (SQL Server: dbo.uspPerfSession)
--   결과: 섹션마다 제목 결과셋 하나와 조회 결과셋. 권한이 없거나 이 버전에 없는 조회는 error 행을 내고 다음 섹션을 계속한다.
--   예: CALL usp_perf_session('ALL', NULL);
DROP PROCEDURE IF EXISTS usp_perf_session;

DELIMITER //
CREATE PROCEDURE usp_perf_session(
  IN p_section  VARCHAR(100),  -- NULL = 수집 섹션, ALL = 전부, DRILL = D1.. 만, A,C,D2 = 나열
  IN p_host     VARCHAR(255)   -- [D1] 클라이언트 주소 (NULL = 전부)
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
    SELECT 'A' AS section, '호스트 / 사용자별 연결 수' AS title;
    SELECT SUBSTRING_INDEX(p.HOST, ':', 1) AS host, p.USER AS user, p.DB AS db, COUNT(*) AS connections, SUM(p.COMMAND = 'Sleep') AS idle FROM performance_schema.processlist AS p GROUP BY SUBSTRING_INDEX(p.HOST, ':', 1), p.USER, p.DB ORDER BY 4 DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'B') THEN
    SELECT 'B' AS section, '명령 상태 분포' AS title;
    SELECT p.COMMAND AS command, COUNT(*) AS sessions, MAX(p.TIME) AS max_seconds FROM performance_schema.processlist AS p GROUP BY p.COMMAND ORDER BY 2 DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'C') THEN
    SELECT 'C' AS section, '연결 카운터' AS title;
    SELECT @@max_connections AS max_connections, ufn_perf_status('Max_used_connections') AS max_used, ufn_perf_status('Threads_connected') AS connected, ufn_perf_status('Connections') AS total_connections, ROUND(ufn_perf_status('Connections') / GREATEST(ufn_perf_status('Uptime'), 1), 2) AS connects_per_sec, ufn_perf_status('Threads_created') AS threads_created, ufn_perf_status('Aborted_clients') AS aborted_clients, ufn_perf_status('Aborted_connects') AS aborted_connects;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'E') THEN
    SELECT 'E' AS section, '클라이언트 라이브러리' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT a.ATTR_NAME AS name, a.ATTR_VALUE AS value, COUNT(*) AS sessions FROM performance_schema.session_connect_attrs AS a WHERE a.ATTR_NAME IN ('_client_name', '_client_version', 'program_name') GROUP BY a.ATTR_NAME, a.ATTR_VALUE ORDER BY 1, 3 DESC;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D1') THEN
    SELECT 'D1' AS section, 'DRILL: 호스트별 연결 상세' AS title;
    SELECT p.ID AS id, p.USER AS user, p.HOST AS host, p.DB AS db, p.COMMAND AS command, p.TIME AS seconds, p.STATE AS state, LEFT(p.INFO, 300) AS query FROM performance_schema.processlist AS p WHERE p_host IS NULL OR SUBSTRING_INDEX(p.HOST, ':', 1) = p_host ORDER BY p.TIME DESC LIMIT 100;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D2') THEN
    SELECT 'D2' AS section, 'DRILL: 결과를 못 받아가는 세션' AS title;
    SELECT p.ID AS id, p.USER AS user, p.HOST AS host, p.TIME AS seconds, LEFT(p.INFO, 300) AS query FROM performance_schema.processlist AS p WHERE p.STATE IN ('Sending to client', 'Writing to net');
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D3') THEN
    SELECT 'D3' AS section, 'DRILL: 장기 유휴 세션 (5분 이상)' AS title;
    SELECT p.ID AS id, p.USER AS user, p.HOST AS host, p.DB AS db, p.TIME AS idle_seconds FROM performance_schema.processlist AS p WHERE p.COMMAND = 'Sleep' AND p.TIME >= 300 ORDER BY p.TIME DESC LIMIT 100;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D4') THEN
    SELECT 'D4' AS section, 'DRILL: 계정별 연결 누적' AS title, IF(@@performance_schema, NULL, 'performance_schema = OFF 라 결과가 비어 있습니다 (설정 파일에서 켜고 재시작)') AS note;
    SELECT a.USER AS user, a.HOST AS host, a.CURRENT_CONNECTIONS AS current_connections, a.TOTAL_CONNECTIONS AS total_connections FROM performance_schema.accounts AS a WHERE a.USER IS NOT NULL ORDER BY a.TOTAL_CONNECTIONS DESC LIMIT 30;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D5') THEN
    SELECT 'D5' AS section, 'DRILL: 오래 도는 세션 상위 25' AS title;
    SELECT p.ID AS id, p.USER AS user, p.DB AS db, p.TIME AS seconds, p.STATE AS state, LEFT(p.INFO, 500) AS query FROM performance_schema.processlist AS p WHERE p.COMMAND NOT IN ('Sleep', 'Daemon') AND p.ID <> CONNECTION_ID() ORDER BY p.TIME DESC LIMIT 25;
  END IF;
  IF ufn_perf_section_enabled(p_section, 'D6') THEN
    SELECT 'D6' AS section, 'DRILL: 연결 실패 원인' AS title;
    SELECT s.VARIABLE_NAME AS name, s.VARIABLE_VALUE AS value FROM performance_schema.global_status AS s WHERE s.VARIABLE_NAME LIKE 'Connection_errors%' OR s.VARIABLE_NAME LIKE 'Aborted%' ORDER BY 1;
  END IF;
  END;
END//

DELIMITER ;