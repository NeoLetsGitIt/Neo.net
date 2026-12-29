-- [Security] 배포가 프로시저를 다시 만들면서 지운 EXECUTE 권한을 역할에 다시 준다 (usp_sec_grant_access 를 쓴 적이 없으면 하는 일이 없다)
CALL usp_sec_refresh_roles();
