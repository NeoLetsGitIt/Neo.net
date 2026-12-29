## 무엇을 하나
오래된 이력을 지운다. 백업 이력, 작업 이력, 이 툴이 모은 기록이 대상이고 업무 데이터는 건드리지 않는다.
## 정하는 법
보존 기간은 되짚어 볼 기간보다 길게 둔다. 백업 이력은 백업 파일을 보관하는 기간보다 길어야 한다. 이력이 없으면 파일이 있어도 복원 순서를 손으로 맞춰야 한다.
### SQL Server
- `msdb` 의 백업 이력은 저절로 지워지지 않는다. 몇 년 쌓이면 백업과 복원 화면이 느려진다.
- 처음 지울 때는 양이 많다. 날짜를 조금씩 당기며 나누어 지운다.
- 에러로그는 다시 시작할 때만 새 파일로 바뀐다. `sp_cycle_errorlog` 로 주기적으로 바꾸면 열어 보기 쉽다.
### PostgreSQL
- 서버가 표로 남기는 이력은 없다. `pg_cron` 을 쓰면 `cron.job_run_details` 가 계속 쌓이므로 지운다.
- 서버 로그 파일은 `log_filename` 과 `log_truncate_on_rotation` 으로 돌려 쓴다.
### MySQL, MariaDB
- `log_output` 이 `TABLE` 이면 `mysql.slow_log` 와 `mysql.general_log` 가 계속 커진다. `TRUNCATE` 로만 비울 수 있다.
- 일반 로그(general log)는 모든 문장을 남긴다. 조사할 때만 켠다.
