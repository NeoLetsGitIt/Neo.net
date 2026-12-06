-- [Config] 설정을 받는 서버 등록 정보   (SQL Server: dbo.ConfigServer)
--   config_server_id 0 은 "전역 설정" 을 뜻하는 예약 값이라 이 테이블에는 없다 (AUTO_INCREMENT 는 1 부터).
--   같은 호스트가 여러 서버 종류를 띄울 수 있어 (host_name, server_type) 이 유일하다.
CREATE TABLE config_server (
  config_server_id  INT               NOT NULL AUTO_INCREMENT,
  server_type       TINYINT UNSIGNED  NOT NULL,
  host_name         VARCHAR(100)      NOT NULL,
  server_no         INT               NULL,
  registered_time   DATETIME          NOT NULL DEFAULT CURRENT_TIMESTAMP,
  CONSTRAINT pk_config_server PRIMARY KEY (config_server_id),
  CONSTRAINT ux_config_server_host_name_server_type UNIQUE (host_name, server_type)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci
  COMMENT = '설정을 받는 서버. config_server_id 0(전역)은 예약 값이라 행이 없다.';
