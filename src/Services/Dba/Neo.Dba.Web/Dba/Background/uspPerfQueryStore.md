## 무엇을 보나
문장마다 쌓인 실행 기록으로 무엇이 느려졌는지 찾는다. 지금 이 순간이 아니라 지난 기간을 볼 때 쓴다.
### SQL Server
Query Store 는 DB 안에 쿼리, 계획, 실행 통계를 시간대별로 저장한다. 다시 시작해도 남고, 계획이 바뀐 시점을 알 수 있다는 것이 계획 캐시와 다르다.
- 한 쿼리에 계획이 여러 개이고 평균 시간이 크게 다르면 계획이 나빠진 것이다.
- 급하면 좋은 계획을 고정한다: `EXEC sp_query_store_force_plan @query_id = 1, @plan_id = 2;`
- 고정은 임시 처방이다. 통계나 인덱스를 고친 뒤 푼다: `sp_query_store_unforce_plan`.
- `READ_ONLY` 로 바뀌어 있으면 용량이 찬 것이다. 최대 크기를 늘리거나 오래된 것을 지운다.
### PostgreSQL
`pg_stat_statements` 는 문장의 모양마다 합계만 쌓는다. 시간대별 기록은 없으므로 두 시점의 차이를 재야 구간을 알 수 있다.
- `mean_exec_time` 만 보지 말고 `stddev_exec_time` 도 본다. 편차가 크면 값에 따라 계획이 달라지는 것이다.
- `rows` 에 비해 `shared_blks_read` 가 크면 많이 읽고 적게 돌려주는 문장이다.
- 16 부터는 `EXPLAIN (GENERIC_PLAN)` 으로 `$1` 이 들어 있는 문장도 실행하지 않고 계획을 본다.
### MySQL, MariaDB
`performance_schema` 의 `events_statements_summary_by_digest` 가 문장의 모양마다 합계를 쌓는다. 다시 시작하면 사라진다.
- 표가 가득 차면 새 모양은 `DIGEST` 가 NULL 인 한 줄로 모인다. 이 줄이 크면 `performance_schema_digests_size` 를 늘린다.
- `SUM_NO_INDEX_USED` 가 있는 문장과, 읽은 행이 보낸 행보다 훨씬 많은 문장을 먼저 본다.
## 다음 행동
문장을 찾으면 쿼리와 실행 계획 화면의 방법으로 계획을 읽는다.
