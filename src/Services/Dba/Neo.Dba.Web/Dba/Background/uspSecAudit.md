## 무엇을 보나
누가 관리자 권한을 가졌는지, 쓰지 않거나 비밀번호가 약한 계정이 있는지, 바깥에 열린 기능이 있는지 본다.
## 읽는 법
- 앱 계정에 관리자 권한이 있는 것이 가장 흔하고 가장 위험하다. 앱의 취약점 하나가 서버 전체로 번진다.
- 사람은 자기 계정으로 들어와야 누가 했는지 남는다. 공용 관리자 계정은 꺼 둔다.
- 결과에 계정 이름이 나온다. 그대로 바깥에 붙여 넣지 않는다.
### SQL Server
- `sysadmin` 뿐 아니라 `securityadmin` 과 `CONTROL SERVER` 도 관리자와 같은 것으로 본다.
- `xp_cmdshell` 과 `TRUSTWORTHY` 는 필요한 이유가 분명하지 않으면 끈다.
- 다른 서버에서 복원한 DB 에는 로그인과 끊어진 사용자(orphaned user)가 남는다.
### PostgreSQL
- 슈퍼유저와 `CREATEROLE`, 그리고 서버의 파일과 프로그램을 쓰는 `pg_execute_server_program` 같은 역할을 본다.
- `pg_hba.conf` 의 `trust` 는 비밀번호를 묻지 않는다. `scram-sha-256` 을 쓴다.
- 14 이하에서 만든 DB 는 `public` 스키마에 누구나 개체를 만들 수 있다: `REVOKE CREATE ON SCHEMA public FROM PUBLIC;`
### MySQL, MariaDB
- 호스트가 `%` 인 관리자 계정과 이름이 빈 계정을 먼저 본다.
- `FILE`, `SUPER`, `GRANT OPTION`, `mysql` DB 의 쓰기 권한은 관리자와 같은 것으로 본다.
- `local_infile` 은 쓰지 않으면 끈다.
