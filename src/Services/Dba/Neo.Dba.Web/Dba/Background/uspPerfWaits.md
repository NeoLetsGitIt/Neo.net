## 무엇을 보나
쿼리가 일하지 않고 무엇을 기다렸는지 본다. 서버가 느린 이유를 추측하지 않고 좁히는 가장 빠른 방법이다.
## 읽는 법
- 누적 값은 서버가 켜진 뒤의 합계다. 지금의 문제는 구간 측정으로 본다.
- 할 일이 없어 쉬는 대기는 빼고 본다. 이 쿼리는 무해한 대기를 미리 뺀다.
- 맨 위의 대기 한두 개에 집중한다. 비율이 낮은 것을 고쳐도 체감되지 않는다.
### SQL Server
- `LCK_*` = 잠금, `PAGEIOLATCH_*` = 디스크 읽기, `WRITELOG` = 로그 쓰기, `SOS_SCHEDULER_YIELD` = CPU.
- `CXPACKET` 과 `CXCONSUMER` 는 병렬 처리의 흔적이다. 그 자체보다 왜 큰 병렬 계획이 나왔는지를 본다.
- `ASYNC_NETWORK_IO` 는 대개 앱이 결과를 천천히 받아 가는 것이다. DB 가 아니라 앱을 본다.
- `PAGELATCH_*` 는 메모리 안의 페이지 경합이다. 이름이 비슷한 `PAGEIOLATCH_*` 와 다르다.
### PostgreSQL
- 서버는 대기를 누적해 두지 않는다. `pg_stat_activity` 를 짧은 간격으로 여러 번 읽어 표본을 모은다.
- `Lock` = 다른 트랜잭션의 잠금, `LWLock` = 서버 내부 경합, `IO` = 디스크, `Client` = 앱을 기다림.
- 대기 이벤트가 비어 있는 `active` 세션은 CPU 를 쓰는 중이다.
### MySQL, MariaDB
- `performance_schema` 의 대기 계측은 기본으로 일부만 켜져 있다. 결과가 비었다고 대기가 없는 것은 아니다.
- `wait/io/table/*` 은 테이블 읽기, `wait/io/file/innodb/*` 은 파일, `wait/synch/*` 은 내부 경합이다.
- MariaDB 는 `performance_schema` 가 꺼진 것이 기본이다. 켜려면 설정 파일에 넣고 다시 시작한다.
## 다음 행동
잠금이면 잠금 화면, 디스크면 디스크 I/O 화면, CPU 면 CPU 화면으로 간다.
