-- [System] DDL 로그 이벤트 트리거를 배포하는 동안 내려 둔다 (배포가 만드는 함수 100여 개가 로그에 쌓이지 않게).
--   zz_tr_log_database_ddl.sql 이 다시 만든다. 이 단계는 한 트랜잭션이라 배포가 실패하면 원래대로 남는다.
DROP EVENT TRIGGER IF EXISTS tr_log_database_ddl;
DROP EVENT TRIGGER IF EXISTS tr_log_database_ddl_drop;