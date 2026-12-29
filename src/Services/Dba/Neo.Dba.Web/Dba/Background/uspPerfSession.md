## 무엇을 보나
누가 어디서 몇 개나 연결했고 지금 무엇을 하는지 본다.
## 읽는 법
- 쉬는 연결이 많은 것은 연결 풀이 정상으로 일하는 모습일 수 있다. 계속 늘기만 하면 앱이 연결을 돌려주지 않는 것이다.
- 쉬면서 트랜잭션을 열어 둔 세션이 가장 위험하다. 잠금을 잡고 정리 작업을 막는다.
### SQL Server
- `sleeping` 이면서 `open_transaction_count` 가 0 보다 큰 세션을 찾는다.
- 앱의 연결 문자열에 `Application Name` 을 넣으면 어느 앱인지 바로 알 수 있다.
### PostgreSQL
- 연결 하나가 프로세스 하나다. 수백 개를 넘으면 PgBouncer 같은 연결 풀을 앞에 둔다.
- `idle in transaction` 이 오래된 세션을 찾고, 앱에는 `application_name` 을 넣는다.
### MySQL, MariaDB
- `Threads_connected` 는 연결 수, `Threads_running` 은 정말 일하는 수다. 뒤의 것이 코어 수를 크게 넘으면 밀리는 것이다.
- `Aborted_connects` 가 늘면 비밀번호나 권한이 틀린 접속, `Aborted_clients` 가 늘면 인사 없이 끊긴 접속이다.
