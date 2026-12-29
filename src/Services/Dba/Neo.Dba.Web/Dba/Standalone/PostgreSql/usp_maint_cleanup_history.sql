-- PostgreSQL 은 백업 · 작업 이력을 표로 남기지 않는다. 쌓이는 것은 pg_cron 의 실행 이력과 서버 로그 파일뿐이다.
-- 화면의 기능이 함께 지우는 CommonDB 의 기록 표는 CommonDB 가 없으면 없다.

-- 1) pg_cron 의 실행 이력이 있는가 (NULL = pg_cron 없음, 할 일 없음)
SELECT to_regclass('cron.job_run_details') AS job_history_table;

-- 2) 있으면 아래 결과의 command 를 검토하고 실행한다 (psql 이면 끝의 ; 대신 \gexec)
SELECT format('DELETE FROM cron.job_run_details WHERE end_time < %L', current_date - {{p_job_history_days}}) AS command
WHERE  to_regclass('cron.job_run_details') IS NOT NULL;

-- 3) 서버 로그 파일의 보존 방법. 파일 이름이 돌아가며 덮어써지는지 확인한다
SELECT name, setting, unit, short_desc FROM pg_settings
WHERE  name IN ('logging_collector', 'log_directory', 'log_filename', 'log_rotation_age', 'log_rotation_size', 'log_truncate_on_rotation') ORDER BY name;
