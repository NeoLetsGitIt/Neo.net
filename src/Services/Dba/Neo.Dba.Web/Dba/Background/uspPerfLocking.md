## 무엇을 보나
누가 누구를 막고 있는지, 그 맨 앞에 있는 세션이 무엇인지 본다. 막힌 세션이 아니라 맨 앞의 세션을 해결해야 풀린다.
## 읽는 법
- 맨 앞의 세션이 쉬고 있는데 트랜잭션이 열려 있으면, 앱이 커밋을 빠뜨렸거나 트랜잭션 안에서 다른 일을 하는 것이다.
- 교착 상태는 서로 반대 순서로 잠글 때 생긴다. DB 가 하나를 골라 취소하므로 앱에는 재시도가 있어야 한다.
- 세션을 끊으면 그동안 한 일을 되돌린다. 오래 걸린 작업은 되돌리는 데도 오래 걸린다.
### SQL Server
- `READ_COMMITTED_SNAPSHOT` 을 켜면 읽기와 쓰기가 서로 막지 않는다. tempdb 사용이 늘어난다.
- 한 문장이 약 5,000개의 잠금을 잡으면 테이블 잠금으로 커질 수 있다. 큰 변경은 나누어 한다.
- 끊기: `KILL 세션번호;`
### PostgreSQL
- 막는 세션은 `pg_blocking_pids(pid)` 로 안다.
- `idle in transaction` 세션은 잠금을 잡을 뿐 아니라 VACUUM 도 막는다. `idle_in_transaction_session_timeout` 을 둔다.
- `ALTER TABLE` 은 기다리는 동안에도 뒤에 온 조회를 모두 막는다. 먼저 `SET lock_timeout = '3s';` 를 준다.
- 문장만 취소: `SELECT pg_cancel_backend(pid);`, 연결 끊기: `SELECT pg_terminate_backend(pid);`
### MySQL, MariaDB
- InnoDB 는 행이 아니라 인덱스를 잠근다. 조건에 맞는 인덱스가 없으면 훑은 행을 모두 잠근다.
- `REPEATABLE READ` 에서는 행 사이의 빈 곳(gap)도 잠근다. 없는 값을 지우거나 고칠 때도 막힐 수 있다.
- 메타데이터 잠금은 끝나지 않은 트랜잭션 때문에 `ALTER TABLE` 이 기다리는 것이다.
- 마지막 교착 상태는 `SHOW ENGINE INNODB STATUS;` 에 있다. 끊기: `KILL 번호;`
