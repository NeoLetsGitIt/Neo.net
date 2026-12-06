-- [Config] 호스트 이름 → 설정용 서버 ID   (SQL Server: dbo.ufnConfigServer)
--   MySQL 에는 테이블 반환 함수가 없어 스칼라 함수로 바꿨다.
--   p_host_name 이 NULL / '' / '*' 이면 0(전역), 등록되지 않았으면 NULL.
--   server_type 이 없는 조회(호스트의 모든 종류)는 쓰는 쪽에서 config_server 를 직접 읽는다.
DROP FUNCTION IF EXISTS ufn_config_server_id;

DELIMITER //
CREATE FUNCTION ufn_config_server_id(p_host_name VARCHAR(100), p_server_type INT)
RETURNS INT
NOT DETERMINISTIC
READS SQL DATA
BEGIN
  IF COALESCE(TRIM(p_host_name), '') IN ('', '*') THEN
    RETURN 0;
  END IF;

  RETURN (SELECT s.config_server_id
          FROM   config_server AS s
          WHERE  s.host_name = p_host_name
          AND    s.server_type = p_server_type);
END //
DELIMITER ;
