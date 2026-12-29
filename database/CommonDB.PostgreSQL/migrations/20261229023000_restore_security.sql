-- 인자가 늘어 새 오버로드가 생기지 않도록 옛 함수를 지운다 (programmable/ 이 다시 만든다)
DROP FUNCTION IF EXISTS usp_maint_backup(text, text, text, boolean, boolean, boolean, boolean);
DROP FUNCTION IF EXISTS usp_mon_collect_health(numeric, numeric, integer, numeric, integer);
