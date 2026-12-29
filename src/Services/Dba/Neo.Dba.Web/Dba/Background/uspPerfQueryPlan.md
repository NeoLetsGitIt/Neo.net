## 무엇을 보나
시간과 자원을 많이 쓴 문장을 찾고, 그 문장이 데이터를 어떻게 읽는지 본다.
## 계획 읽는 법
- 예상 행 수와 실제 행 수를 비교한다. 10배 넘게 차이 나는 첫 자리에서 문제가 시작된다. 통계나 조건식을 본다.
- 많이 읽고 거의 다 버리는 자리를 찾는다. 인덱스가 필요한 곳이다.
- 조건에서 열을 함수로 감싸거나 형식이 다르면 인덱스를 쓰지 못한다. `WHERE YEAR(d) = 2026` 은 날짜 범위로 바꾼다.
### SQL Server
- `Key Lookup` 이 많이 되풀이되면 필요한 열을 인덱스의 `INCLUDE` 에 넣는다.
- `CONVERT_IMPLICIT` 경고는 형식이 맞지 않는다는 뜻이다. `VARCHAR` 열을 `NVARCHAR` 파라미터와 비교할 때 자주 나온다.
- 같은 쿼리가 어떤 때만 느리면 파라미터 스니핑을 의심한다. 처음 들어온 값에 맞춘 계획이 계속 쓰이는 것이다.
- 계획 캐시의 통계는 다시 컴파일되거나 메모리에서 밀려나면 사라진다.
### PostgreSQL
- `EXPLAIN (ANALYZE, BUFFERS)` 는 문장을 정말 실행한다. 변경하는 문장은 트랜잭션 안에서 하고 되돌린다.
- `Rows Removed by Filter` 가 크면 인덱스 후보다.
- `Sort Method: external merge` 는 정렬이 디스크로 넘쳤다는 뜻이다.
- `pg_stat_statements` 는 `shared_preload_libraries` 에 넣고 다시 시작해야 쓸 수 있다.
### MySQL, MariaDB
- `EXPLAIN` 의 `type` 이 `ALL` 이면 전체 스캔, `Extra` 의 `Using filesort` 와 `Using temporary` 는 정렬이나 임시 테이블이다.
- 실제로 실행해 재는 것은 MySQL 이 `EXPLAIN ANALYZE 문장`, MariaDB 가 `ANALYZE 문장` 이다.
- 문장은 값을 지운 모양(digest)으로 묶인다. 같은 모양의 문장이 하나로 합쳐져 보인다.
