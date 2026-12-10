# NeoApp

[Neo.net](https://github.com/NeoLetsGitIt/Neo.net) 프레임워크로 만든 저장소입니다. 프레임워크는 NuGet(`Neo.*`)과 npm(`@neoletsgitit/*`) 패키지로 받습니다. 버전은 `Directory.Packages.props` 의 `NeoVersion` 에 있습니다.

## 처음 한 번: 패키지 토큰

Neo.net 패키지는 GitHub Packages 에 있습니다. GitHub Packages 는 패키지를 받을 때도 토큰이 필요합니다.

1. GitHub → Settings → Developer settings → Personal access tokens (classic) 에서 `read:packages` 권한으로 토큰을 만듭니다.
2. 환경 변수 `NEO_PACKAGES_TOKEN` 에 넣습니다. `nuget.config` 와 `clients/.npmrc` 가 이 값을 읽습니다.

```powershell
[Environment]::SetEnvironmentVariable('NEO_PACKAGES_TOKEN', '<토큰>', 'User')   # 새 터미널부터 적용
```

CI 는 `.github/workflows/ci.yml` 이 토큰을 넣어 줍니다. 같은 조직의 저장소라면, 패키지 설정의 **Manage Actions access** 에 이 저장소를 추가하면 됩니다.

Expo 앱은 `.github/workflows/expo-release.yml` 로 배포합니다: `expo-<앱 폴더>-v1.0.0` 태그를 푸시하면 EAS 가 빌드해 스토어로 올립니다. 처음 한 번 할 일(`eas init`, 서명 키, `EXPO_TOKEN`, EAS 환경 변수 `NEO_PACKAGES_TOKEN`)은 Neo.net 의 `docs/DISTRIBUTION.md` "Expo 앱 배포"를 보세요.

## 서비스 만들기

```powershell
./scripts/new-service.ps1 -Name Orders                          # React 웹 (기본)
./scripts/new-service.ps1 -Name Orders -Web blazor              # C# 화면
./scripts/new-service.ps1 -Name Orders -Web react -Mobile expo  # 웹 + 앱
./scripts/new-service.ps1 -Name Orders -Web none                # API 만
./scripts/new-service.ps1 -Name Orders -Model -Data ef -NoSample # 예시 없이: 회원 기능 · 빈 첫 화면 · 빈 엔티티 모델
```

`-NoSample` 이 없으면 예시(Item 목록 · 편집 화면, `-Model` 이면 생성 예시 Note)가 들어갑니다 — 구조를 익힐 때 쓰고, 실제 서비스는 `-NoSample` 로 시작하면 예시를 지울 필요가 없습니다.

개발 DB 는 `src/Services/<Name>/Neo.<Name>.Web/appsettings.Development.json` 에 설정하고 연결 문자열에 비밀번호를 쓰지 않습니다 (`appsettings.json` 의 주석: SQL Server Windows 인증, PostgreSQL pgpass, MySQL · MariaDB 환경 변수 `Neo__Database__ConnectionString`). 테스트는 SqliteMemory 로 고정되어 개발 DB 설정과 무관합니다.

실행에 필요한 것: .NET 10 SDK, Node 22 이상 (React/Expo 를 쓸 때), PowerShell.

DB 구조를 바꾼 뒤 (EF 엔티티 · `model/<Name>` XML) 4개 엔진 마이그레이션을 한 번에 추가합니다:

```powershell
./scripts/add-migration.ps1 -Service Orders -Name AddOrderNote   # 모델이 있으면 먼저 생성 → 엔진마다 dotnet ef migrations add
./scripts/add-migration.ps1 -Service Orders -Remove              # 엔진마다 마지막 마이그레이션 지우기 (DB 에 적용 전)
./scripts/add-migration.ps1 -Service Orders -Name AddOwner -OwnerDefault <회원 ID>   # 기존 테이블에 소유자 필드를 더할 때: 기존 행을 그 회원 것으로
```

기존 테이블에 소유자 필드(`owner="true"`)를 더하면 기존 행의 소유자가 빈 문자열이 되어 아무에게도 보이지 않습니다 — 스크립트가 알려 주고, `-OwnerDefault` 면 넘기는 `UPDATE` 를 마이그레이션에 넣습니다.

DB 공급자는 `Infrastructure/DependencyInjection.cs` 의 `AddNeoDatabase<…DbContext>(db, MigrationAssemblies.ByConvention("Neo.<Name>.Migrations"))` 가 설정(`Neo:Database:Provider`)으로 고릅니다.

## 실행

```powershell
cp .env.example .env
docker compose up -d sqlserver redis mailpit aspire-dashboard   # 쓰는 인프라만 골라서 띄운다
dotnet run --project src/Services/Orders/Neo.Orders.Web
```

서비스의 기본 DB 설정(`appsettings.json`)은 SQLite 메모리 DB 입니다. 그래서 처음에는 docker 없이도 실행됩니다. SQL Server, PostgreSQL, MySQL, MariaDB 로 바꾸는 예시는 같은 파일의 주석에 있습니다.

## 프레임워크 버전 올리기

```powershell
./scripts/update-neo.ps1 -Version 1.3.0
dotnet build; dotnet test
```

이 스크립트가 함께 갱신하는 것:
- NuGet 버전
- npm 버전 (로컬 배포본 `file:…/<owner>-<패키지>-<버전>.tgz` 경로도)
- 공통 빌드 설정(`build/`)

서비스 TS 설정(`clients/packages/<서비스>-api/orval.config.ts` 등)은 저장소 코드라 바꾸지 않고, 새 템플릿과 다르면 알려 줍니다 (템플릿 것은 `artifacts/neo-update/`). 한 번에 바꾸려면 `-UpdateClientConfig` (바꾼 뒤 `git diff` 로 손으로 고친 부분 확인).

## 폴더

| 경로 | 내용 |
|---|---|
| `src/Services/<Name>/` | 서비스 (Domain, Contracts, Application, Infrastructure, Migrations, Web — `-NoSample` 이면 Domain 없음) |
| `tests/Services/Neo.<Name>.Tests/` | 서비스 테스트 (`new-service.ps1` 이 만듦) |
| `clients/` | React 웹, Expo 앱, 서버 계약(OpenAPI)에서 만든 TS SDK |
| `build/` | 공통 빌드 설정. 직접 고치지 않습니다. `update-neo.ps1` 이 덮어씁니다 |
| `scripts/` | `new-service.ps1`, `add-migration.ps1`, `update-neo.ps1` |
