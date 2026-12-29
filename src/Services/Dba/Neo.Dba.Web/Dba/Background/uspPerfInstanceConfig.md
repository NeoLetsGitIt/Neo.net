## 무엇을 보나
서버 설정 가운데 성능과 안정성에 큰 영향을 주는 것을 본다. 설치할 때의 기본값이 서버 크기에 맞지 않는 경우가 많다.
## 생각하는 법
설정은 한 번에 하나씩 바꾸고 전후를 비교한다. 여러 개를 함께 바꾸면 무엇이 효과가 있었는지 알 수 없다. 다시 시작해야 적용되는 것과 바로 적용되는 것도 구분한다.
### SQL Server
- `max server memory` 가 기본값이면 메모리를 끝까지 쓴다. 운영체제 몫(대략 4GB 또는 10%)을 남긴다.
- `max degree of parallelism` 은 NUMA 노드의 코어 수 이하, 보통 8 이하로 둔다.
- `cost threshold for parallelism` 의 기본값 5 는 너무 낮다. 25~50 에서 시작해 본다.
- `optimize for ad hoc workloads` 는 한 번만 쓰이는 계획이 많은 서버에서 메모리를 아낀다.
### PostgreSQL
- `shared_buffers` 는 전체 메모리의 25% 안팎에서 시작한다.
- `effective_cache_size` 는 할당이 아니라 옵티마이저에게 주는 힌트다. 전체의 50~75% 로 둔다.
- `work_mem` 은 정렬과 해시 하나마다 쓰인다. 세션 수를 곱해서 생각한다.
- SSD 라면 `random_page_cost` 를 1.1 정도로 낮춘다. 기본값 4 는 하드디스크 기준이다.
### MySQL, MariaDB
- `innodb_buffer_pool_size` 가 가장 중요하다. DB 전용 서버라면 메모리의 50~75% 로 둔다.
- `innodb_flush_log_at_trx_commit` = 1 과 `sync_binlog` = 1 이 커밋한 데이터를 잃지 않는 조합이다. 빠르게 하려고 낮추면 정전 때 마지막 커밋을 잃을 수 있다.
- `max_connections` 를 올리면 연결마다 쓰는 버퍼도 그만큼 늘어난다.
