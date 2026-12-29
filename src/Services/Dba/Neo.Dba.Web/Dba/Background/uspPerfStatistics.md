## 무엇을 보나
옵티마이저는 통계로 몇 행이 나올지 짐작해 계획을 고른다. 통계가 낡으면 짐작이 틀리고, 어제까지 빠르던 쿼리가 갑자기 느려진다.
## 읽는 법
갱신한 날짜보다 갱신한 뒤 바뀐 행의 비율이 중요하다. 바뀌지 않는 테이블의 통계는 오래되어도 괜찮다. 큰 테이블에 날마다 새 날짜가 들어오는 경우가 가장 위험하다. 통계에는 오늘 날짜가 없기 때문이다.
### SQL Server
- 자동 갱신은 바뀐 행이 대략 `SQRT(1000 × 행 수)` 를 넘으면 일어난다 (호환성 수준 130 이상).
- 표본 비율이 낮아 분포를 놓치면 `UPDATE STATISTICS 테이블 WITH FULLSCAN;` 을 한다.
- 인덱스를 `REBUILD` 하면 그 인덱스의 통계도 전체를 읽어 갱신된다. `REORGANIZE` 는 갱신하지 않는다.
### PostgreSQL
- autovacuum 이 `ANALYZE` 도 한다. 기본은 테이블의 10% 가 바뀌었을 때라서 큰 테이블은 늦다. 테이블마다 `autovacuum_analyze_scale_factor` 를 낮춘다.
- 함께 움직이는 열(시, 구)은 `CREATE STATISTICS` 로 관계를 알려 준다.
- 큰 버전으로 올린 뒤에는 통계가 없을 수 있다. 바로 `ANALYZE` 를 한다.
### MySQL, MariaDB
- InnoDB 는 인덱스마다 몇 페이지(`innodb_stats_persistent_sample_pages`, 기본 20)만 표본으로 읽는다. 큰 테이블에서 짐작이 틀리면 늘린다.
- 인덱스가 없는 열의 분포는 히스토그램으로 준다. MySQL 은 `ANALYZE TABLE t UPDATE HISTOGRAM ON c;`, MariaDB 는 `ANALYZE TABLE t PERSISTENT FOR ALL;` 이다.
