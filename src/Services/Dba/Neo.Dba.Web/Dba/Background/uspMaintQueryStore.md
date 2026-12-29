## 무엇을 하나
쿼리 통계를 모으는 기능의 설정을 맞추고 쌓인 것을 정리한다.
### SQL Server
- `QUERY_CAPTURE_MODE = AUTO` 는 어쩌다 한 번 도는 사소한 쿼리를 뺀다. `ALL` 은 금방 찬다.
- 용량이 다 차면 `READ_ONLY` 로 바뀌고 더 모으지 않는다. `SIZE_BASED_CLEANUP_MODE = AUTO` 와 넉넉한 `MAX_STORAGE_SIZE_MB` 를 함께 둔다.
- 모두 지우면(`CLEAR ALL`) 고정해 둔 계획도 사라진다.
### PostgreSQL
- `pg_stat_statements_reset()` 은 합계를 모두 지운다. 지우기 전에 필요한 것을 복사해 둔다.
- `pg_stat_statements_info` 의 `dealloc` 이 늘면 자리가 모자라 문장이 밀려난 것이다. `pg_stat_statements.max` 를 늘리고 다시 시작한다.
### MySQL, MariaDB
- `TRUNCATE TABLE performance_schema.events_statements_summary_by_digest;` 는 데이터가 아니라 통계를 0 으로 돌린다.
- 배포한 직후에 비우면 새 버전의 문장만 볼 수 있다.
## 알아 둘 것
지운 통계는 되돌릴 수 없다. 이 통계를 읽어 가는 모니터링 도구가 있으면 그래프가 끊긴다.
