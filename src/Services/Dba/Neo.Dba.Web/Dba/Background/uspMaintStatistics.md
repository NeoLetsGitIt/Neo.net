## 무엇을 하나
바뀐 행이 많은 테이블의 통계를 새로 만든다. 부담이 작고 효과가 커서 유지보수 가운데 가장 먼저 자동으로 돌릴 만하다.
## 언제 하나
- 많은 데이터를 넣거나 지운 직후.
- 예상 행 수와 실제 행 수가 크게 다를 때.
- 갱신한 뒤에는 관련된 쿼리가 새 계획을 만든다. 드물게 더 나쁜 계획이 나올 수 있으니 바쁜 시간은 피한다.
### SQL Server
- 표본으로 충분하지 않은 테이블에만 `FULLSCAN` 을 준다.
- `sp_updatestats` 는 한 행만 바뀌어도 갱신한다. 큰 DB 에서는 고른 것만 하는 편이 낫다.
### PostgreSQL
- `ANALYZE` 는 읽기와 쓰기를 막지 않는다.
- 분포가 고르지 않은 열은 표본을 늘린다: `ALTER TABLE t ALTER COLUMN c SET STATISTICS 500;` 그다음 `ANALYZE t;`
- 파티션 테이블의 부모는 autovacuum 이 해 주지 않는다. 직접 `ANALYZE` 한다.
### MySQL, MariaDB
- `ANALYZE TABLE` 은 기본으로 binlog 에 남아 복제 서버에서도 돈다. 막으려면 `NO_WRITE_TO_BINLOG` 를 준다.
- 긴 쿼리가 도는 테이블에 하면 뒤에 온 쿼리가 기다릴 수 있다. 버전에 따라 다르므로 한가할 때 한다.
