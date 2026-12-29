-- 이 DB 는 백업 · 작업 이력을 남기지 않는다. 서버에 쌓이는 것은 표로 남기도록 설정한 느린 쿼리 로그와 일반 로그, 그리고 binlog 다 (binlog 는 "binlog 정리" 기능).
-- 화면의 기능이 지우는 CommonDB 의 기록 표는 CommonDB 가 없으면 없다.

-- 1) 로그를 표로 남기고 있는가 (log_output 에 TABLE 이 있어야 쌓인다)
SELECT @@log_output AS log_output, @@slow_query_log AS slow_query_log, @@general_log AS general_log;

-- 2) 쌓인 양
SELECT 'mysql.slow_log' AS table_name, COUNT(*) AS row_count, MIN(start_time) AS oldest FROM mysql.slow_log
UNION ALL SELECT 'mysql.general_log', COUNT(*), MIN(event_time) FROM mysql.general_log;

-- 3) 비우기: 이 표들은 DELETE 를 쓸 수 없고 통째로 비운다. 필요하면 먼저 복사해 두고 앞의 -- 를 지워 실행한다
-- TRUNCATE TABLE mysql.slow_log;
-- TRUNCATE TABLE mysql.general_log;
