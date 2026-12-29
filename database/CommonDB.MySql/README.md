# CommonDB.MySql

> 게시하면 DB 배포까지 자동으로 실행된다. 연결 문자열 저장과 사용법은 [database/README.md](../README.md).

`CommonDB` (SQL Server) 를 MySQL 8.4 로 옮긴 것 — Config, 그리고 운영용 프로시저(System · Utility · Maintenance · Performance · Monitor · Security · Transfer · Model).
구조와 작업 흐름은 [CommonDB.PostgreSQL](../CommonDB.PostgreSQL/README.md) 과 같다 — **Config 의 테이블 · CRUD 프로시저는 엔티티 XML 에서 생성, Atlas 는 테이블 변경 스크립트 생성, DbUp 은 실행**.

```
schema/*.g.sql        테이블 최종 모습 — 생성기 출력 (Atlas 비교 기준)
schema/*.sql          손으로 쓴 테이블 (log_error · log_maintenance · log_health_check · transfer_*)
migrations/           테이블 변경 스크립트 (Atlas 생성, 이름 변경은 생성기의 *_neo_rename.sql) + atlas.sum   → DbUp 1단계, 한 번만 (schemaversions)
programmable/*.sql    손으로 쓴 DROP + CREATE PROCEDURE/FUNCTION     → DbUp 2단계, 매번 전부
programmable/*.g.sql  생성 CRUD 프로시저 (CALL usp_config_get_server(…)) → 같은 2단계
test/config_smoke.sql
```

생성 프로시저는 기본값이 없어 모든 입력을 순서대로 받는다 (인자가 없으면 NULL — 기본값이 있는 열은 `COALESCE`). 결과는 행, 오류는 `SIGNAL SQLSTATE 'CF00n'` (`MYSQL_ERRNO 5000n`).
경로 열(`full_key` · `parent_key` · `config_path`)의 `VARCHAR(500)` 등 MySQL 만의 타입은 엔티티 XML 의 `<DbType engine="mysql">` 로 적는다.

```powershell
./database/scripts/verify.ps1 -Engine MySql                          # 배포 + 스모크 (기본 DB: commondb_verify)
./database/scripts/verify.ps1 -Engine MySql -SchemaCheck -Test       # + migrations/ ≡ schema/ (Atlas) + 엔드포인트 통합 테스트
./database/scripts/verify.ps1 -Engine MySql -NewMigration add_xxx    # schema/ 와의 차이 → migrations/ 에 새 파일
./database/scripts/verify.ps1 -Engine MySql -Database commondb -ListOnly
dotnet run -- "Server=localhost;Port=3306;Database=commondb;Uid=root;Pwd=<pw>;AllowPublicKeyRetrieval=true;SslMode=None" --list
```

저장소 루트에서 실행한다 — 비밀번호는 `client.cnf` 에서 읽고 출력하지 않는다 (Atlas · 테스트에는 환경 변수로 넘긴다). 실패하면 종료 코드 1.
`migrations/20261208030001_codegen_comments.sql` 은 생성 schema/ 로 바꿀 때의 차이 (COMMENT) 다.

## 객체

| SQL Server | MySQL | 비고 |
|---|---|---|
| ConfigServer / ConfigKeyValue / LogConfigRequest | config_server / config_key_value / log_config_request | BIN2 → `utf8mb4_bin`, 계산 컬럼 → `GENERATED ... VIRTUAL` |
| ufnConfigServer | `ufn_config_server_id` (스칼라) | 테이블 반환 함수가 없다 |
| ufnConfigEffective | 각 프로시저 안의 `ROW_NUMBER()` 하위 쿼리 | 〃 |
| (ImportJson 1단계, @Debug) | `usp_config_flatten_json(json, p_select)` | 임시 테이블 `tmp_config_node` 를 채움 |
| uspConfig* 6개 | `usp_config_*` | 결과는 결과셋, 등록 id 는 OUT 인자 |

### 운영용 프로시저

파일 번호: 2xx System · Utility, 3xx Maintenance, 40x~42x Performance, 43x Monitor, 44x Security (449 는 배포의 마지막에 역할의 권한을 다시 준다), 5xx Transfer, 6xx Model. 인자 설명은 파일 머리말에 있다.

| SQL Server | MySQL | 다른 점 |
|---|---|---|
| uspLogErrorHandle · uspLogErrorPrint | usp_log_error_handle · usp_log_error_print | 오류 정보를 인자로 받는다 (`GET DIAGNOSTICS`) |
| trLogDatabaseDDL, LogDatabase | (없음) | DDL 트리거가 없는 엔진이다. 필요하면 감사 플러그인을 쓴다 |
| uspCreateDirectory | usp_create_directory | 폴더를 만드는 명령을 돌려준다 |
| (없음) | usp_describe_procedure | DBA 화면이 인자와 구역을 읽는다 |
| uspMaint* 10개 | usp_maint_* | `p_execute` 가 TRUE 가 아니면 명령만 보여 준다. 프로시저 안에서 못 하는 명령은 `status = 'MANUAL'` 과 명령 문장으로 돌려준다 (백업, MySQL 의 CHECK TABLE · PURGE BINARY LOGS) |
| uspPerf* 15개 | usp_perf_* | 구역마다 제목 결과셋과 내용 결과셋이 온다. 구역이 실패하면 `error` 한 행이 오고 다음 구역으로 간다 |
| uspMonCollectHealth | usp_mon_collect_health | 결과를 `log_health_check` 에 남긴다 (시각은 UTC). MySQL 에만 있는 항목(복제, undo 정리, AUTO_INCREMENT 소진, 이벤트 실패 등)을 본다. 남은 디스크 용량은 SQL 로 알 수 없어 점검하지 않는다. 전체 백업은 `usp_maint_backup` 이 만든 명령(`p_record`)으로 받은 것만 안다. 예약은 DBA 화면(`Neo.Dba.Web`)이 켜져 있는 동안 30분마다, 또는 이벤트로 `CALL usp_mon_collect_health(NULL, NULL, NULL, NULL, NULL, NULL)` |
| uspMaintRestore · uspMaintRestoreTest | usp_maint_restore · usp_maint_restore_test | `mysqladmin` · `mysql` 명령을 만든다. 복원 시험은 기록된 마지막 백업을 쓰고, 개체 수가 백업 때와 같으면 기록한다 |
| uspSecAudit | usp_sec_audit | 관리자 계정, 모든 DB 권한, 암호 없음 · 약한 암호, 암호화하지 않은 접속, DEFINER |
| uspSecGrantAccess, DbaReader · DbaOperator | usp_sec_grant_access | 역할 `dba_reader` · `dba_operator` 를 만들고 준다. 프로시저가 만든 계정의 권한으로 돌므로 **DB 전체에 EXECUTE 를 주지 않는다** |
| uspTransfer* 11개 | usp_transfer_* | 규칙은 같은 XML (`schema` 속성만 없다). 데이터는 JSON 문서 |
| uspGetSchema… · uspCheckSchema… · uspCompareSchemaObject · uspCreateFullScriptFromXml | 같은 이름, `xml` → `json` | 명세가 XML 이 아니라 JSON 이다. DB 이름을 인자로 받는다 |
| ufnTransferSplitList, ufnFormatDataType, UT_SCHEMA | usp_transfer_split_list, (없음), (없음) | 표를 돌려주는 함수가 없다. 타입은 information_schema 가 완성된 문자열로 준다 |

- **유지 관리 인자 차이**: `usp_maint_index` 는 조각화 하한 대신 `p_min_free_mb` 를 받는다. `usp_maint_query_store` 는 문장 통계 표가 찼을 때 비운다. 작업 이력 정리와 차등 백업(MySQL)은 해당 기능이 없다.
- **모델 함수의 본문**: MySQL 의 information_schema 는 프로시저 · 함수 · 트리거 · 이벤트 본문의 문자열 속 따옴표와 역슬래시를 풀어서 준다. 비교에는 쓸 수 있지만 다시 만들 때는 `usp_create_full_script_from_json` 이 알려 주는 `mysqldump` 명령을 쓴다.
- **파일**을 서버에서 직접 읽고 쓰려면 FILE 권한과 `secure_file_priv` 설정이 필요하다. 기본은 클라이언트 명령을 돌려준다.
- 문장 · 대기 통계는 `performance_schema` 가 켜져 있어야 나온다 (꺼져 있으면 제목의 `note` 로 알린다).
- 프로시저 본문이 사용자 변수(`@neo_…`)를 쓰므로 배포 연결에 `AllowUserVariables=true` 가 필요하다 (실행기가 넣는다). 부르는 쪽에는 필요 없다.

```sql
CALL usp_maint_index(DATABASE(), NULL, NULL, NULL, NULL, NULL, FALSE, NULL);   -- 할 일만 보기
CALL usp_perf_health(NULL);
CALL usp_get_schema_from_db(NULL, @schema);  SELECT @schema;
```

## SQL Server / PostgreSQL 과 다른 점

- **기본값 인자가 없다**: 모든 인자를 순서대로 넘기고 `NULL` = 기본값.
  `CALL usp_config_get_value(1, '/db', 'game-01', NULL);`
- **오류**: `SIGNAL SQLSTATE 'CF002'~'CF005'` (MYSQL_ERRNO 50002~50005). MESSAGE_TEXT 는 128자까지.
- **트랜잭션**: 쓰기 프로시저는 스스로 `START TRANSACTION / COMMIT`, 오류면 `ROLLBACK` 후 다시 던진다.
  MySQL 은 바깥 트랜잭션을 알 방법이 없어서 **트랜잭션 안에서 부르면 안 된다** (START TRANSACTION 이 바깥 것을 커밋). MariaDB 는 가능.
- **JSON 정규화**: MySQL JSON 은 키를 (길이, 바이트) 순으로 정렬하고 중복 키는 마지막 값만 남긴다.
  → `ordinal` 이 원본 순서가 아니고 (조회 JSON 의 키 순서도 바뀜), **중복 키 검사를 할 수 없다**. 숫자·배열도 정규화된 문자열로 저장된다.
- **경로 500자** (SQL Server 700): utf8mb4 4바이트 × InnoDB 인덱스 3072 바이트 제한.
- **임시 테이블은 한 문장에서 두 번 못 쓴다** (Can't reopen table) → 객체 조립은 `tmp_config_json_agg` 를 거친다.
- `CREATE OR REPLACE PROCEDURE` 가 없어 DROP + CREATE (권한이 사라지고, 교체 중 잠깐 객체가 없다).
- DDL 은 자동 커밋 → DbUp 트랜잭션을 쓰지 않는다.
- `atlas migrate lint` 는 Atlas Pro 전용.
- **DB 기본 문자셋**: 프로시저 인자·변수는 DB 기본 문자셋을 따른다. 기준선 migration 첫 줄에서 `ALTER DATABASE CHARACTER SET utf8mb4` 로 맞춘다.
- **DELIMITER**: DbUp(MySqlConnector)은 `DELIMITER` 가 문장 맨 앞일 때만 인식한다. 주석 바로 뒤에 두면 실패하므로 앞에 `DROP ...;` 를 두거나 파일 첫 줄에 쓴다.
- `dbup-mysql` 이 끌어오는 MySqlConnector 2.3.5 는 취약성(GHSA-473q-m89c-ghf8)이 있어 2.6.2 를 직접 참조한다.

## 필요한 것

- MySQL 8.0.19 이상 (ON DUPLICATE KEY UPDATE 의 `AS new`, JSON_TABLE, 재귀 CTE), 예제는 8.4 LTS
- Atlas CLI, NuGet `dbup-mysql` 6.1.0

## 로컬 검증 환경 (이 PC)

| 항목 | 위치 |
|---|---|
| MySQL 8.4.9 (ZIP, 서비스 아님) | `%LOCALAPPDATA%\Programs\mysql84`, 설정 `my.ini`, 127.0.0.1:3306 |
| root 비밀번호 | `%LOCALAPPDATA%\Programs\mysql84\client.cnf` (`mysql --defaults-extra-file=...`) |
| DB | `commondb_verify` (배포·스모크), `commondb_verify_atlas_dev` (Atlas 비교 — verify.ps1 이 만들고 지운다), `neo_it_config_*` (통합 테스트) |

```powershell
Start-Process "$env:LOCALAPPDATA\Programs\mysql84\mysql-8.4.9-winx64\bin\mysqld.exe" -ArgumentList "--defaults-file=`"$env:LOCALAPPDATA\Programs\mysql84\my.ini`"" -WindowStyle Hidden
```
