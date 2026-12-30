# Neo.net

웹/앱 서비스 개발을 위한 .NET 10 공통 프레임워크와 표준 서비스 구조.

- **데이터**: MS-SQL · PostgreSQL · MySQL · MariaDB · 메모리 DB · JSON/XML 파일을 하나의 `IRepository` 로 (설정만 바꿔 교체), Dapper 직접 SQL/SP, 로컬·Azure Blob·S3 파일 저장소
- **비즈니스**: `Result` 기반 오류 처리, CRUD 서비스 기반 클래스, 검증, CQRS 디스패처, 도메인/통합 이벤트
- **회원**: ASP.NET Core Identity — 화면은 쿠키, API/앱은 JWT (자동 선택), 이메일 인증·비밀번호 재설정, 2단계 인증(TOTP·복구 코드), 소셜 로그인(Google/카카오/네이버, 웹·앱), 리프레시 토큰(회전·재사용 감지·유예 재시도·동시 갱신에 안전·기기별 폐기), 앱·게임용 게스트(기기) 로그인 · 승격과 Apple/Google 네이티브 ID 토큰 로그인
- **다국어**: 한국어(기본)·영어 — 프레임워크 메시지, 화면(IStringLocalizer), 앱(XAML), 요청 언어 자동 선택
- **배포**: 공급자별 EF 마이그레이션, Dockerfile + docker-compose, GitHub Actions CI, GHCR 푸시 + staging/production 배포(승인·자동 롤백) — docker compose 서버 또는 쿠버네티스(Kustomize, Gateway API)
- **앱 스토어**: Google Play(.aab) · TestFlight(.ipa) · Mac App Store(.pkg) 업로드 워크플로
- **웹/앱**: MVC·Minimal API·Blazor 기반 클래스, 전역 예외 → ProblemDetails / MVVM, 인증 세션, MAUI 샘플(Android·iOS·macOS·Windows)
- **화면 선택**: 서버는 ASP.NET Core 하나, 화면은 서비스마다 C# (Blazor·MAUI) 또는 TS (React·Expo) — 같은 API·회원·문구 카탈로그, C# DTO 에서 TS SDK 자동 생성(OpenAPI → orval), React 기반 코드는 `@neo/react` (Blazor 의 `Neo.Blazor` 에 해당), Expo 앱 공통은 `@neo/react-native`. 회원 화면(로그인·가입·2단계 인증)은 화면 종류마다 프레임워크가 제공 — `Neo.Identity.Blazor`, `Neo.Maui`, `NeoLoginPage`, `NeoLoginForm`
- **새 서비스**: `scripts/new-service.ps1 -Name Orders -Web react|blazor|none -Mobile expo|none [-Model [-Data ef]] [-NoSample]` (`dotnet new neo-service`)
- **다른 프로젝트에서 쓰기**: NuGet `Neo.*` + npm `@neoletsgitit/*` + 템플릿 `Neo.Templates` 를 GitHub Packages 로 배포 (`framework-v*` 태그) → `dotnet new neo-solution` 으로 새 저장소 시작 — [docs/DISTRIBUTION.md](docs/DISTRIBUTION.md)
- **실시간**: SignalR 허브 기반(`Neo.Realtime`) — JWT(헤더·쿼리), 프레즌스(메모리·Redis — 접속자 목록·수 API, 접속·퇴장 알림, 죽은 서버의 연결은 임대로 정리), 중복 접속 정책(다른 기기 로그인 시 이전 연결 끊기), MessagePack, Redis 백플레인, 서버 push 추상화(`IRealtimeNotifier`)
- **게임 · 앱 보호** (설정으로 켠다, 기본 꺼짐): `Idempotency-Key` 멱등 처리(메모리 · Redis), 요청 제한(`Neo:Web:RateLimit` — 사용자 · IP · 엔드포인트별, 429 + Retry-After, `Store: Redis` 면 서버 여러 대가 한도를 나눠 씀), 최소 클라이언트 버전(플랫폼별, 426 + 업데이트 주소), 회원 제재(기간 · 영구, 로그인 · 갱신 · API · 실시간 차단과 즉시 연결 종료, 관리자 API) — SDK 가 형식 있는 오류 · 이벤트 · 429 재시도로 받는다
- **재화 · 아이템 원장 · 아웃박스** (`Neo.Economy` · `Neo.Data.Outbox`): 덧붙이기만 하는 원장(잔액 0 미만 없음 — 앱 검사 + DB CHECK 제약, 동시성 토큰 + 재시도로 동시 차감에 안전, 사유 · 참조 ID 로 한 번만 반영, 여러 자산을 함께), 같은 저장으로 넣는 트랜잭션 아웃박스(→ `IEventBus`, 재시도 · 여러 서버에서 한 번씩), 내 지갑 · 원장 · 관리자 지급 API
- **AI 모델 순서** (`Neo.Ai` · `useAiRun`): 기기 안의 AI(무료) → 저가 모델(기본) → 고가 모델(고른 한 번만). 기본 모델 · 가격 · 한 달 요금 한도 · 하루 횟수는 설정으로, 실행 버튼 옆 모델 선택은 React · Expo · Blazor 컴포넌트로
- **게임 클라이언트 (C#)**: `Neo.Client` · `Neo.Client.Realtime` (netstandard2.1 — Unity · Godot, + net10.0) — `ApiResult`·ProblemDetails 매핑, 로그인 세션·토큰 자동 갱신, 실시간 허브 연결, 게스트(기기) · Apple/Google ID 토큰 로그인, 엔티티 API 클라이언트 생성(`neo-codegen` `client` 출력 · `new-service.ps1 -Client`), Unity UPM 패키지(`clients/unity`, WebGL 실시간 브리지 포함) · Godot 어댑터(`clients/godot`) — Unity 6 Standalone · WebGL, Godot 4.7 .NET 에서 실제 서버로 검증 (모바일 미검증 — 기기 검증 절차: [docs/DEVICE_VERIFICATION.md](docs/DEVICE_VERIFICATION.md))
- **게임 클라이언트 (TS)**: `@neo/game-client` (React 없음 — Cocos Creator · 웹 게임 · Node 봇) — C# SDK 와 같은 모양 (`ApiResult`, 세션 자동 갱신, 게스트 · Apple/Google, `If-Match` · `Idempotency-Key`), 실시간 `@neo/game-client/realtime` (`@microsoft/signalr`), 엔티티 API TS 클라이언트 생성(`neo-codegen` `tsClient` 출력 · `new-service.ps1 -TsClient`), Cocos Creator 3.8+ 어댑터(`clients/cocos`) — Cocos Creator 3.8.8 웹 빌드에서 실제 서버로 검증 (네이티브 미검증)
- **외부 서비스**: Redis(캐시·분산 잠금), RabbitMQ(이벤트 버스), SMTP(MailKit)
- **관측성**: Serilog 구조화 로그 + OpenTelemetry 추적/메트릭 (OTLP)
- **기타**: 보안(해시·암호화), 네트워크(HTTP·TCP), 백그라운드 작업, 유틸리티, 테스트 지원

자세한 설계는 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) 를 참고하세요.

## 구조

| 폴더 | 내용 |
|---|---|
| `src/Framework/<그룹>/` | 재사용 프레임워크 — 기능별 그룹: **Core** · **Data** · **Business** · **Integration** · **Presentation** · **Identity** · **Client** · **Testing**. 의존은 Core 쪽으로만 흐르고 서비스 코드를 참조하지 않습니다 (ARCHITECTURE §1.1, `FrameworkStructureTests` 가 검사) |
| `src/Services/<서비스>/` | 실구현 — 프레임워크 위의 서비스·샘플 (Heroes, Sample, AdventureWorks, WideWorldImporters) |
| `database/` | 공통 DB(CommonDB) — SQL Server(SSDT) · PostgreSQL · MySQL · MariaDB (Atlas + DbUp) |
| `clients/` | TS 화면 (React 웹 · Expo 앱) 과 npm 패키지(`@neo/game-client` 포함), Unity · Godot · Cocos 어댑터 |
| `samples/` | 프레임워크를 써 본 예제 — **Neo Clicker** (`samples/Clicker`: 게스트 로그인 · 실시간 · 재화 원장 · 멱등 · 요청 제한을 쓰는 클릭 게임, 서버 + Godot 4 .NET 클라이언트, 헤드리스 검증 시나리오) · **Neo Wander** (`samples/World`: MMORPG 존 서버 — 게스트 로그인 · 캐릭터 · 20Hz 틱 · 시야 · NPC · 골드 줍기(원장) · 출구로 서버 간 존 이동 · 재접속, 서버 + Godot 4 .NET 클라이언트, 봇 · 부하 도구) · **Neo Drop** (`samples/Drop`: 서버가 입력 기록을 다시 두어 점수를 검증하는 낙하 블록 퍼즐 — 전체 / 일간 랭킹 · 플레이 보상 · 접속자 수, 서버 + Cocos Creator 3.8 웹 클라이언트(TS SDK)) · **Neo Chess** (`samples/Chess`: 방 · 빠른 대전 · 서버가 판정하는 실시간 대국 · 재접속 후 이어 두기 · 중복 접속 kick · 접속자 목록, 직접 구현한 규칙 엔진, 서버 + Godot 4 .NET 클라이언트, 두 클라이언트가 메이트까지 두는 헤드리스 시나리오) · **Neo Board** (`samples/Board`: 보드게임 18종 — 공개 · 비밀번호 · 아이디 초대 세션, 세션 목록, 서버가 판정하는 차례제 · 실시간 게임, 재접속 · 서버 재시작 뒤 이어 하기, 서버 + PC · 폰 웹 클라이언트(TS SDK, 설치하는 웹앱 · Capacitor 앱) · Godot 4 .NET 전용 앱) · **모락모락 부엌** (`samples/Cook`: 재료를 끌어다 합치고 섞어 손님 주문을 내는 요리 퍼즐, 요리 84가지, 서버 없는 폰 · PC 웹. 같은 주문을 먼저 내는 쪽이 이기는 난입 대전은 보드게임 서버가 판정) |
| `play/` | Windows 에서 더블클릭으로 샘플 게임의 서버 · 클라이언트를 함께 실행 ([play/README.md](play/README.md)) |
| `tests/Framework` · `tests/Services` · `tests/Samples` | 프레임워크 테스트 (서비스 미참조) · 서비스별 테스트 · 예제 테스트 |
| `templates/` · `scripts/` · `deploy/` · `.github/workflows/` | 새 서비스·새 저장소 템플릿 / 생성·패키징 스크립트 / 운영 배포 / CI·릴리스 |

| 솔루션 | 범위 |
|---|---|
| `Neo.net.sln` | 전체 (Visual Studio — MAUI 워크로드·SSDT 필요) |
| `Neo.net.Server.slnf` | MAUI·SQL 프로젝트를 뺀 전체 (CI) |
| `Neo.Framework.slnf` | 프레임워크 + 프레임워크 테스트 (프레임워크 배포) |
| `Neo.Database.slnf` | DB 배포 실행기 3개 |

## 빠른 시작

```powershell
# 빌드 + 테스트 (MAUI 제외 — 워크로드 불필요)
dotnet build Neo.net.Server.slnf
dotnet test Neo.net.Server.slnf

# 프레임워크만 (샘플 서비스 없이 — 프레임워크 배포 워크플로가 쓰는 범위)
dotnet test Neo.Framework.slnf

# 전체 스택을 컨테이너로 (앱 + SQL Server/MariaDB/PostgreSQL/MySQL/Redis/RabbitMQ/Mailpit/MinIO/Aspire 대시보드)
Copy-Item .env.example .env
docker compose up -d --build        # Heroes :8081, Sample :8082, 메일 :8025, 로그/추적 :18888

# Heroes (Blazor + 회원 + API) — 기본: SQLite 메모리 DB, 시드 데이터 포함
dotnet run --project src/Services/Heroes/Neo.Heroes.Web --launch-profile Neo.Heroes.Web

# Heroes MAUI 앱 (위 서버 실행 후, Windows)
dotnet build src/Services/Heroes/Neo.Heroes.Maui -f net10.0-windows10.0.19041.0 -t:Run

# Sample (MVC + API)
dotnet run --project src/Services/Sample/Neo.Sample.Web

# TS 화면 (Heroes 서버 실행 후) — React 웹 :5173/app/, Expo 앱
cd clients; npm install
npm run dev -w @neo/heroes-web
npm run dev -w @neo/heroes-mobile

# 기존 DB 샘플 (로컬 SQL Server 의 AdventureWorks2017 / WideWorldImporters, Windows 인증) — ARCHITECTURE §10.1
dotnet run --project src/Services/AdventureWorks/Neo.AdventureWorks.Web          # :7210 · React :5174 · Expo
dotnet run --project src/Services/WideWorldImporters/Neo.WideWorldImporters.Web  # :7220 · React :5175 · Expo

# 공통 DB 배포 + 스모크 테스트 (로컬 PostgreSQL / MySQL / MariaDB) — ARCHITECTURE §1.3
./database/scripts/verify.ps1 -Engine All
```

| 서비스 | 화면 | API 문서 |
|---|---|---|
| Heroes | https://localhost:7190/heroes · /app/heroes (React, 빌드 후 — ARCHITECTURE §6.4) | https://localhost:7190/swagger |
| Sample | https://localhost:7180/Products | https://localhost:7180/swagger |
| AdventureWorks | https://localhost:7210/products · React http://localhost:5174/app/ | https://localhost:7210/swagger |
| WideWorldImporters | https://localhost:7220/stock-items · React http://localhost:5175/app/ | https://localhost:7220/swagger |

## 요구 사항

- .NET 10 SDK (MAUI 앱은 MAUI 워크로드 추가), Node.js 22+ (TS 화면 — `clients/`)
- 줄 끝은 LF 로 고정 (`.gitattributes`). 이 설정 전에 Windows 에서 받은 작업 트리는 변경 사항이 없을 때 한 번 다시 체크아웃하세요: `git rm -r --cached . -q; git reset --hard`
- 솔루션 전체(`Neo.net.sln`) 빌드에는 MAUI 워크로드가 필요합니다 — 없으면 `Neo.net.Server.slnf` 를 사용하세요
- EF 마이그레이션 추가: `./scripts/add-migration.ps1 -Service <서비스> -Name <이름>` (네 공급자 한 번에, 엔티티 모델이 있으면 먼저 생성 · `-Remove` 로 되돌리기). 직접: `dotnet tool restore` 후 `dotnet ef migrations add <이름> --project src/Services/<서비스>/Neo.<서비스>.Migrations.<SqlServer|MariaDb|PostgreSql|MySql>` (네 공급자 모두)
- CI: `.github/workflows/ci.yml` — 빌드·테스트·취약점 검사 / TS 클라이언트 / 서비스 템플릿 / 배포본으로 만든 소비자 저장소 시험 / 실제 서버 통합 테스트 / Docker e2e / MAUI 빌드(Windows·Android·iOS 시뮬레이터·Mac Catalyst) / 쿠버네티스 매니페스트
- 배포: `.github/workflows/release.yml` — `master` 푸시 → staging, `v*` 태그 → production(승인). 서버·GitHub 설정은 [docs/ARCHITECTURE.md §9.3](docs/ARCHITECTURE.md) 참고
  - 프레임워크 패키지: `framework-v*` 태그 → `.github/workflows/publish-framework.yml` (NuGet·npm·템플릿 → GitHub Packages). 로컬 시험: `scripts/pack-framework.ps1` + `scripts/test-consumer.ps1`
  - 쿠버네티스: 저장소 변수 `DEPLOY_TARGET=kubernetes` → `deploy/k8s` + `deploy-k8s.yml` (§9.5)
- 앱 스토어: `app-v*` 태그 → `.github/workflows/mobile-release.yml` (§9.4). iOS/macOS 빌드는 Mac 필요 (Windows 에서 컴파일 확인만: `-p:NeoAppleTargets=true`)
- Expo 앱: `expo-<앱>-v*` 태그 (예 `expo-heroes-mobile-v1.0.0`) → `.github/workflows/expo-release.yml` → EAS Build·Submit (§9.4.1, 처음 설정은 `docs/DISTRIBUTION.md` §3)
- `database/CommonDB` 는 SQL Server 데이터베이스 프로젝트(.sqlproj)로 Visual Studio(SSDT)에서 빌드합니다 (`dotnet build Neo.net.sln` 은 이 프로젝트에서 실패 — VS 또는 VS MSBuild 사용). PostgreSQL·MySQL·MariaDB 판은 `dotnet` 만으로 빌드·배포합니다 (각 폴더 README). 네 DB 모두 게시하면 DB 까지 자동 배포됩니다 ([database/README.md](database/README.md))
