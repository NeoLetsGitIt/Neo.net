# CommonDB.MySql

`CommonDB` (SQL Server) 의 **Config** 객체를 MySQL 8.4 로 옮긴 예제.
구조와 작업 흐름은 [CommonDB.PostgreSQL](../CommonDB.PostgreSQL/README.md) 과 같다 — **Atlas 는 테이블 변경 스크립트 생성, DbUp 은 실행**.

```
schema/         테이블 최종 모습 (Atlas 비교 기준)
migrations/     테이블 변경 스크립트 (Atlas 생성) + atlas.sum   → DbUp 1단계, 한 번만 (schemaversions)
programmable/   DROP + CREATE PROCEDURE/FUNCTION              → DbUp 2단계, 매번 전부
test/config_smoke.sql
```

```powershell
$env:ATLAS_DEV_URL = "mysql://root:<pw>@localhost:3306/atlas_dev"     # 비교 전용 빈 스키마
atlas migrate hash --env dev
atlas migrate diff add_xxx --env dev
dotnet run -- "Server=localhost;Port=3306;Database=commondb;Uid=root;Pwd=<pw>;AllowPublicKeyRetrieval=true;SslMode=None" --list
```

배포 + 스모크 테스트를 한 번에 (저장소 루트에서 — 비밀번호는 `client.cnf` 에서 읽고 출력하지 않는다. 실패하면 종료 코드 1):

```powershell
./database/scripts/verify.ps1 -Engine MySql                       # 기본 DB: commondb_verify
./database/scripts/verify.ps1 -Engine MySql -Database commondb -ListOnly
```

## 객체

| SQL Server | MySQL | 비고 |
|---|---|---|
| ConfigServer / ConfigKeyValue / LogConfigRequest | config_server / config_key_value / log_config_request | BIN2 → `utf8mb4_bin`, 계산 컬럼 → `GENERATED ... VIRTUAL` |
| ufnConfigServer | `ufn_config_server_id` (스칼라) | 테이블 반환 함수가 없다 |
| ufnConfigEffective | 각 프로시저 안의 `ROW_NUMBER()` 하위 쿼리 | 〃 |
| (ImportJson 1단계, @Debug) | `usp_config_flatten_json(json, p_select)` | 임시 테이블 `tmp_config_node` 를 채움 |
| uspConfig* 6개 | `usp_config_*` | 결과는 결과셋, 등록 id 는 OUT 인자 |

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
| DB | `commondb_verify` (배포·테스트), `atlas_dev` (Atlas 비교 전용) |

```powershell
Start-Process "$env:LOCALAPPDATA\Programs\mysql84\mysql-8.4.9-winx64\bin\mysqld.exe" -ArgumentList "--defaults-file=`"$env:LOCALAPPDATA\Programs\mysql84\my.ini`"" -WindowStyle Hidden
```
