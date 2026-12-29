-- [Maintenance] 서버 밖에서 끝난 작업을 log_maintenance 에 남긴다
--   pg_dump / pg_restore 는 서버에 기록을 남기지 않는다. usp_maint_backup · usp_maint_restore_test 가 만든 명령이 성공했을 때 이어서 부르고,
--   usp_mon_collect_health 가 이 기록으로 마지막 백업과 복원 시험을 점검한다.
--   오류: CF002 잘못된 인자
CREATE OR REPLACE FUNCTION usp_maint_record(
  p_action         text,   -- BACKUP_FULL / RESTORE_TEST
  p_database_name  text,
  p_object_name    text    -- 백업 파일 경로
)
RETURNS void
LANGUAGE plpgsql
AS $$
BEGIN
  IF p_action IS NULL OR p_action NOT IN ('BACKUP_FULL', 'RESTORE_TEST') OR coalesce(p_database_name, '') = '' OR coalesce(p_object_name, '') = '' THEN
    RAISE EXCEPTION '인자가 잘못되었습니다. p_action = BACKUP_FULL/RESTORE_TEST, p_database_name 과 p_object_name 필요' USING ERRCODE = 'CF002';
  END IF;
  INSERT INTO log_maintenance (run_id, procedure_name, database_name, object_name, action, command, end_time, status)
  VALUES (gen_random_uuid(), CASE p_action WHEN 'BACKUP_FULL' THEN 'usp_maint_backup' ELSE 'usp_maint_restore_test' END, p_database_name, p_object_name, p_action, '(서버 밖에서 실행)', clock_timestamp(), 'SUCCESS');
END;
$$;
