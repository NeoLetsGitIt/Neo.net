## 무엇을 하나
권장 값과 다른 설정을 찾아 바꾸는 명령을 만든다.
## 쓰는 법
권장 값은 대부분의 서버에 맞는 출발점일 뿐이다. 누군가 일부러 바꾼 값일 수 있으니 이유를 먼저 확인한다. 바꾸기 전의 값을 적어 둔다.
### SQL Server
- `AUTO_SHRINK` 와 `AUTO_CLOSE` 는 끈다. 줄였다 늘렸다 하며 조각나고, 열고 닫느라 느려진다.
- `PAGE_VERIFY` 는 `CHECKSUM` 으로 둔다. 이미 있던 페이지는 다시 쓰일 때 체크섬이 붙는다.
- 파일 자동 증가는 % 가 아니라 MB 로 둔다. % 는 파일이 커질수록 한 번에 너무 크게 는다.
- 옛 버전에서 옮긴 DB 는 호환성 수준이 그대로다. 올리면 계획이 바뀔 수 있으니 Query Store 를 켜고 비교한다.
### PostgreSQL
- `ALTER SYSTEM SET` 은 `postgresql.auto.conf` 에 쓰고, `SELECT pg_reload_conf();` 뒤에 적용된다.
- `pg_settings` 의 `context` 가 `postmaster` 인 것은 다시 시작해야 적용된다. `pending_restart` 로 확인한다.
- DB 나 역할마다 다르게 줄 수 있다: `ALTER ROLE r SET work_mem = '64MB';`
### MySQL, MariaDB
- `SET GLOBAL` 은 다시 시작하면 사라지고, 이미 연결된 세션에는 적용되지 않는 것이 많다.
- MySQL 8 은 `SET PERSIST` 로 남길 수 있다. MariaDB 에는 없으므로 설정 파일도 함께 고친다.
