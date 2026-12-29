-- [Security] 새로 생긴 프로시저의 권한을 역할에 준다 (usp_sec_grant_access 를 쓴 적이 없으면 하는 일이 없다)
CALL usp_sec_refresh_roles();
