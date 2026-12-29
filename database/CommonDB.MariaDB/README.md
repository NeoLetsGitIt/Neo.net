# CommonDB.MariaDB

> 게시하면 DB 배포까지 자동으로 실행된다. 연결 문자열 저장과 사용법은 [database/README.md](../README.md).

`CommonDB` (SQL Server) 를 MariaDB 11.4 로 옮긴 것 — Config, 그리고 운영용 프로시저(System · Utility · Maintenance · Performance · Monitor · Security · Transfer · Model).
[CommonDB.MySql](../CommonDB.MySql/README.md) 을 바탕으로 MariaDB 에 맞게 고쳤다 — 구조·인자·오류 코드는 같다. 운영용 프로시저의 대응표와 사용법은 MySQL 판 README 에 있다. Config 의 테이블(`schema/*.g.sql`) 과 CRUD 프로시저(`programmable/*.g.sql`) 는 엔티티 XML 에서 생성한다 (기본 정렬 `utf8mb4_uca1400_ai_ci`, `CREATE OR REPLACE PROCEDURE`).

```powershell
./database/scripts/verify.ps1 -Engine MariaDB                          # 배포 + 스모크 (기본 DB: commondb_verify)
./database/scripts/verify.ps1 -Engine MariaDB -SchemaCheck -Test       # + migrations/ ≡ schema/ (Atlas) + 엔드포인트 통합 테스트
./database/scripts/verify.ps1 -Engine MariaDB -NewMigration add_xxx    # schema/ 와의 차이 → migrations/ 에 새 파일
./database/scripts/verify.ps1 -Engine MariaDB -Database commondb -ListOnly
dotnet run -- "Server=localhost;Port=3307;Database=commondb;Uid=root;Pwd=<pw>;SslMode=None" --list
```

저장소 루트에서 실행한다 — 비밀번호는 `client.cnf` 에서 읽고 출력하지 않는다. `migrations/20261208030024_codegen_comments.sql` 은 생성 schema/ 로 바꿀 때의 차이 (COMMENT) 다. 필드 · 테이블 이름을 바꾸면 생성기가 `migrations/<시각>_neo_rename.sql` (RENAME) + `atlas.sum` 을 만든다 (docs/ENTITY_CODEGEN.md §10.1).

## MySQL 판과 다른 점

| 항목 | MySQL | MariaDB |
|---|---|---|
| 함수·프로시저 교체 | DROP + CREATE | `CREATE OR REPLACE` (권한 유지, 객체가 사라지는 순간 없음) |
| 바깥 트랜잭션 | 알 수 없음 → 트랜잭션 안에서 호출 금지 | `@@in_transaction` 으로 확인. 있으면 SAVEPOINT 까지만 되돌림 (SQL Server 의 `@@TRANCOUNT` 패턴) |
| JSON | 이진 형식, 키 정렬·중복 키 병합 | 텍스트 그대로 → **원본 키 순서(ordinal) 유지**. 중복 키는 `JSON_KEYS` 가 합치지만 `JSON_LENGTH` 와 비교해 검출 (`dup_keys`) |
| ON DUPLICATE KEY UPDATE | `VALUES (...) AS new` / `new.col` | `VALUES(col)` |
| 기본 콜레이션 | `utf8mb4_0900_ai_ci` | `utf8mb4_uca1400_ai_ci` |
| Atlas URL | `mysql://` | `maria://` |
| DELIMITER | 앞에 `DROP ...;` 가 있어 문제없음 | 각 파일 **첫 줄**에 `DELIMITER //` (DbUp 이 주석 뒤의 DELIMITER 를 못 알아본다) |
| CHECK TABLE · PURGE BINARY LOGS | 프로시저 안에서 못 한다 → MANUAL | `p_execute = TRUE` 면 실행한다 |
| 차등 백업 | SKIPPED | `mariadb-backup` 명령을 돌려준다 |
| 상태 점검 (usp_mon_collect_health) | 손상 기록과 이벤트 실패도 본다 (`performance_schema.error_log`) | 그 표가 없어 **보지 못한다** → 서버의 오류 로그 파일을 본다. 복제는 복제 스레드로 판단한다 |
| 권한 점검 (usp_sec_audit) | 약한 방식(mysql_native_password)도 알린다 | 기본 방식이 mysql_native_password 라 알리지 않는다. PUBLIC 권한을 본다 |
| 역할 (usp_sec_grant_access) | 배포가 EXECUTE 를 지워 449 가 다시 준다 | 권한이 남는다. 계정마다 기본 역할이 하나뿐이라 이미 있으면 바꾸지 않는다 |
| 모델: 프로시저 · 함수 · 이벤트의 원문 | information_schema 에 원문이 없다 → `mysqldump` | `mysql.proc` · `mysql.event` 에서 읽는다 (SELECT 권한 필요). 본문에 역슬래시가 있는 트리거만 MANUAL |
| 모델: 대상 DB 에 만들기 | 테이블 · 뷰 · 제약만 | 프로시저 · 함수 · 트리거 · 이벤트 · 시퀀스까지 |
| performance_schema | 기본 켜짐 | **기본 꺼짐** → 문장 · 대기 통계를 보려면 `performance_schema = ON` 으로 재시작 |
| 서버 기본 문자셋 | utf8mb4 | **11.4 이하는 latin1** → 기준선 migration 이 `ALTER DATABASE CHARACTER SET utf8mb4` 로 맞춘다 (안 하면 한글 메시지에서 Illegal mix of collations) |

나머지(기본값 인자 없음 → NULL, 경로 500자, `SIGNAL SQLSTATE 'CF00x'`, 임시 테이블 재참조 불가)는 MySQL 판과 같다.

## 필요한 것

- MariaDB 10.10 이상 (JSON_TABLE 10.6, `uca1400` 콜레이션 10.10), 예제는 11.4 LTS
- Atlas CLI, NuGet `dbup-mysql` 6.1.0 (MariaDB 도 같은 패키지)

## 로컬 검증 환경 (이 PC)

| 항목 | 위치 |
|---|---|
| MariaDB 11.4.14 (ZIP, 서비스 아님) | `%LOCALAPPDATA%\Programs\mariadb114`, 설정 `data\my.ini`, 127.0.0.1:3307 |
| root 비밀번호 | `%LOCALAPPDATA%\Programs\mariadb114\client.cnf` (`mariadb --defaults-extra-file=...`) |
| DB | `commondb_verify` (배포·스모크), `commondb_verify_atlas_dev` (Atlas 비교 — verify.ps1 이 만들고 지운다), `neo_it_config_*` (통합 테스트) |

```powershell
Start-Process "$env:LOCALAPPDATA\Programs\mariadb114\mariadb-11.4.14-winx64\bin\mariadbd.exe" -ArgumentList "--defaults-file=`"$env:LOCALAPPDATA\Programs\mariadb114\data\my.ini`"" -WindowStyle Hidden
```
