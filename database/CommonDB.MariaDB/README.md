# CommonDB.MariaDB

`CommonDB` (SQL Server) 의 **Config** 객체를 MariaDB 11.4 로 옮긴 예제.
[CommonDB.MySql](../CommonDB.MySql/README.md) 을 바탕으로 MariaDB 에 맞게 고쳤다 — 구조·인자·오류 코드는 같다.

```powershell
$env:ATLAS_DEV_URL = "maria://root:<pw>@localhost:3307/atlas_dev"     # 비교 전용 빈 스키마
atlas migrate hash --env dev
atlas migrate diff add_xxx --env dev
dotnet run -- "Server=localhost;Port=3307;Database=commondb;Uid=root;Pwd=<pw>;SslMode=None" --list
```

배포 + 스모크 테스트를 한 번에 (저장소 루트에서 — 비밀번호는 `client.cnf` 에서 읽고 출력하지 않는다. 실패하면 종료 코드 1):

```powershell
./database/scripts/verify.ps1 -Engine MariaDB                       # 기본 DB: commondb_verify
./database/scripts/verify.ps1 -Engine MariaDB -Database commondb -ListOnly
```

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
| DB | `commondb_verify` (배포·테스트), `atlas_dev` (Atlas 비교 전용) |

```powershell
Start-Process "$env:LOCALAPPDATA\Programs\mariadb114\mariadb-11.4.14-winx64\bin\mariadbd.exe" -ArgumentList "--defaults-file=`"$env:LOCALAPPDATA\Programs\mariadb114\data\my.ini`"" -WindowStyle Hidden
```
