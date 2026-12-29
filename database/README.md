# CommonDB 배포

| DB | 게시할 프로젝트 | 배포 방식 |
|---|---|---|
| SQL Server | `CommonDB.SQLServer.Deploy` | DacFx 로 대상 DB 와 비교해 차이만 적용 (SQL 원본은 `CommonDB.SQLServer`) |
| PostgreSQL | `CommonDB.PostgreSQL` | DbUp (`migrations/` 한 번, `programmable/` 매번) |
| MySQL | `CommonDB.MySql` | 〃 |
| MariaDB | `CommonDB.MariaDB` | 〃 |

## 게시할 때 자동 배포

위 프로젝트를 **게시**하면 게시가 끝난 뒤 DB 배포까지 자동으로 실행된다. 빌드나 F5 로는 배포되지 않는다.

**1. 연결 문자열 저장 (DB 마다 한 번).** 이 PC 의 사용자 비밀(`%APPDATA%\Microsoft\UserSecrets`)에 저장되고 저장소에는 들어가지 않는다. 암호는 평문으로 저장된다. 저장하지 않은 DB 는 건너뛴다.

```powershell
cd database
dotnet user-secrets set ConnectionString "Server=서버;Database=CommonDB;Integrated Security=true;TrustServerCertificate=true" --project CommonDB.SQLServer.Deploy
dotnet user-secrets set ConnectionString "Host=서버;Port=5432;Database=commondb;Username=postgres;Password=암호" --project CommonDB.PostgreSQL
dotnet user-secrets set ConnectionString "Server=서버;Port=3306;Database=commondb;Uid=root;Pwd=암호" --project CommonDB.MySql
dotnet user-secrets set ConnectionString "Server=서버;Port=3306;Database=commondb;Uid=root;Pwd=암호" --project CommonDB.MariaDB
```

자동 배포를 끄려면 `dotnet user-secrets remove ConnectionString --project <프로젝트>`.

**2. 게시.** Visual Studio 에서 프로젝트를 오른쪽 클릭 → [게시] → `DeployDatabase` 프로필 → [게시]. 명령줄에서는 `dotnet publish CommonDB.PostgreSQL`. 배포가 실패하면 게시도 실패로 끝난다.

| 하고 싶은 것 | 명령 |
|---|---|
| 바뀔 내용만 보기 | `dotnet run --project <프로젝트> -- "<연결 문자열>" --list` |
| 게시만 하고 배포하지 않기 | `dotnet publish <프로젝트> -p:DeployDatabaseOnPublish=false` |
| 게시 없이 배포 | `dotnet run --project <프로젝트> -- "<연결 문자열>"` |

운영 DB 는 먼저 백업한다. MySQL · MariaDB 는 DDL 이 자동 커밋되어 중간에 실패해도 되돌려지지 않는다.

## SQL Server 에서 알아 둘 점

- `CommonDB.SQLServer` 를 오른쪽 클릭해 게시하면 지금처럼 SSDT 게시 창이 열린다. 저장한 연결 문자열로 바로 배포하려면 `CommonDB.SQLServer.Deploy` 를 게시한다. 이 도구는 SSDT 없이도 실행된다.
- `CommonDB.SQLServer.sqlproj` 의 Build 항목만 배포한다. 새 SQL 파일은 `.sqlproj` 에 넣어야 한다.
- 데이터가 사라질 변경은 오류로 막고, 중간에 실패하면 되돌린다. 프로젝트에 없는 테이블 · 프로시저는 그대로 두지만, **프로젝트에 있는 테이블에 직접 추가한 컬럼 · 인덱스 · 제약은 지운다** (컬럼은 테이블에 행이 있으면 막힌다).
- 이미 있는 DB 의 옵션(복구 모델 등)과 정렬은 바꾸지 않는다.
- CHECK 제약 두 개(`CK_ConfigKeyValue_type`, `CK_TransferRule_execute_type`)는 SQL Server 가 식을 다르게 저장해서 배포할 때마다 다시 만들어진다.
