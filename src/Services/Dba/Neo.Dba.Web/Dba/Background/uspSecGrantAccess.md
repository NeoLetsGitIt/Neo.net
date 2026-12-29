## 무엇을 하나
서버를 진단하는 데 필요한 권한만 준다. 진단하는 사람에게 관리자 권한은 필요 없다.
## 원칙
- 사람이 아니라 역할에 권한을 주고, 사람을 역할에 넣는다. 회수할 때 역할에서 빼기만 하면 된다.
- 업무 데이터를 읽는 권한은 넣지 않는다. 다만 실행 중인 문장 안에 든 값은 보일 수 있다.
### SQL Server
- `VIEW SERVER STATE` 가 DMV 를 보는 권한이다. SQL Server 2022 부터는 더 좁은 `VIEW SERVER PERFORMANCE STATE` 도 있다.
- 백업 이력과 작업 이력은 `msdb` 에 있어 그쪽 권한이 따로 필요하다.
### PostgreSQL
- `pg_monitor` 역할이 진단용 뷰를 모두 볼 수 있게 한다.
- `pg_signal_backend` 는 다른 세션을 끊는 권한이다. 슈퍼유저의 세션은 끊을 수 없다.
- 17 부터 `pg_maintain` 으로 VACUUM, ANALYZE, REINDEX 를 맡길 수 있다.
### MySQL, MariaDB
- `PROCESS` 가 있어야 다른 사람의 세션과 InnoDB 상태가 보인다.
- 역할을 준 뒤 기본 역할로 지정해야 접속할 때 켜진다. MySQL 은 `ALTER USER … DEFAULT ROLE`, MariaDB 는 `SET DEFAULT ROLE … FOR` 다.
- 계정은 이름과 호스트의 쌍이다. `a@localhost` 와 `a@%` 는 다른 계정이다.
