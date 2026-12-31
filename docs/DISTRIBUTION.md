# 다른 프로젝트에서 Neo.net 쓰기 (배포)

Neo.net 프레임워크는 이 저장소에서 개발합니다. 다른 저장소는 프레임워크를 **패키지**로 받아서 씁니다.

| 배포본 | 내용 | 받는 곳 |
|---|---|---|
| NuGet `Neo.*` (37개) | `src/Framework/<그룹>/*` 각 프로젝트 — 그룹(Core · Data · Business · Config · Economy · Integration · Presentation · Identity · Client · Testing)은 폴더 정리일 뿐 패키지 ID 는 `Neo.<이름>` 그대로 | `https://nuget.pkg.github.com/neoletsgitit/index.json` |
| npm `@neoletsgitit/client`, `game-client`, `i18n`, `settings`, `ui`, `react`, `app`, `react-native` | `clients/packages/neo-client`, `neo-game-client`, `neo-i18n`, `neo-settings`, `ui`, `neo-react`, `neo-app`, `neo-react-native` (JS + 타입 선언) | `https://npm.pkg.github.com` |
| NuGet `Neo.Templates` | `dotnet new neo-solution` (새 저장소), `dotnet new neo-service` (서비스) | NuGet 과 같은 피드 |
| NuGet `Neo.CodeGen` (dotnet 도구 `neo-codegen`) | `tools/Neo.CodeGen` — 엔티티 정의 XML → DB 객체 · C# 코드 ([ENTITY_CODEGEN.md](ENTITY_CODEGEN.md)). neo-solution 의 `dotnet-tools.json` 에 같은 버전으로 들어 있다 | NuGet 과 같은 피드 |
| 게임 클라이언트 SDK — NuGet `Neo.Client` · `Neo.Client.Realtime` · `Neo.Config.Client` (위 37개에 포함, `netstandard2.1` + `net10.0`. `Neo.Config.Contracts` 도 두 대상, netstandard2.1 판은 `System.Text.Json` · `System.ComponentModel.Annotations` 패키지에 의존) | .NET 앱 · Godot 4(.NET) 는 NuGet 으로 그대로 받는다. **Unity** 는 NuGet 을 직접 못 받으므로 `./scripts/pack-unity.ps1` 이 `clients/unity/com.neoletsgitit.client/Plugins` 에 DLL 을 모으고, 그 폴더를 UPM 패키지(디스크·git URL)로 넣는다 — 아직 패키지 피드로 올리지 않음 | NuGet 과 같은 피드 / Unity 는 저장소에서 직접 |
| TS 게임 · 앱 SDK — npm `@neoletsgitit/game-client` (React 없음, `@microsoft/signalr` 는 선택 peer — 실시간을 쓸 때만) | 웹 게임 · Node 봇은 npm 으로, **Cocos Creator** 는 게임 프로젝트 루트에 npm 으로 받고 `clients/cocos/assets/neo` 를 복사한다. Unity WebGL 실시간 브리지(`NeoRealtimeBridge.jspre`)는 npm 으로 내지 않고 `pack-unity.ps1` 이 Unity 패키지에 넣는다 | npm 과 같은 피드 / Cocos 어댑터 · Unity 는 저장소에서 직접 |

모든 배포본은 **같은 버전**으로 함께 나갑니다. 받는 저장소는 `Directory.Packages.props` 의 `NeoVersion` 하나만 보면 됩니다.

```text
Neo.net 저장소                                      다른 저장소 (dotnet new neo-solution)
  src/Framework/** ──dotnet pack──▶ Neo.*  ─────────▶ <PackageReference Include="Neo.Web" />
  clients/packages ──pack-shared──▶ @neoletsgitit/* ─▶ "@neo/client": "npm:@neoletsgitit/client@^1.2.0"
  templates/*      ──dotnet pack──▶ Neo.Templates ──▶ dotnet new neo-solution / neo-service
  tools/Neo.CodeGen ─dotnet pack──▶ Neo.CodeGen ───▶ dotnet tool restore → dotnet neo-codegen generate model/Orders
              framework-v1.2.0 태그 → publish-framework.yml → GitHub Packages
```

---

## 1. 새 저장소 시작하기 (받는 쪽)

### 1.1 처음 한 번: 토큰과 피드

GitHub Packages 는 패키지를 **받을 때도** 토큰이 필요합니다.

1. GitHub → Settings → Developer settings → Personal access tokens (classic) 에서 `read:packages` 권한 토큰을 만듭니다.
2. 환경 변수와 NuGet 피드를 등록합니다. 피드 등록은 템플릿을 설치하기 위해 필요합니다.

```powershell
[Environment]::SetEnvironmentVariable('NEO_PACKAGES_TOKEN', '<토큰>', 'User')
dotnet nuget add source https://nuget.pkg.github.com/neoletsgitit/index.json -n neo -u neo -p <토큰> --store-password-in-clear-text
```

### 1.2 저장소 만들기

```powershell
dotnet new install Neo.Templates          # 최신 버전 (특정 버전: Neo.Templates::1.2.0)
dotnet new neo-solution -n Acme           # ./Acme 폴더에 새 저장소
cd Acme
git init
./scripts/new-service.ps1 -Name Orders    # React 웹 (기본). -Web blazor|none, -Mobile expo, -Model (엔티티 모델 → 생성 코드, ENTITY_CODEGEN.md §11.4) [-Data ef (EF 저장소, §11.5)], -NoSample (예시 없이 빈 첫 화면 · 빈 모델)
dotnet build; dotnet test
```

`neo-solution` 이 만드는 것:

| 파일 | 역할 |
|---|---|
| `Acme.sln` | 솔루션. 서비스를 만들면 자동으로 추가됩니다 |
| `Directory.Packages.props` | `NeoVersion`, `NeoPackageOwner`, Neo.* 패키지 버전, 저장소 전용 패키지 |
| `build/Neo.Common.props`, `build/Neo.Packages.props` | Neo.net 과 같은 공통 빌드 설정과 외부 패키지 버전. **직접 고치지 않습니다** (`update-neo.ps1` 이 덮어씁니다) |
| `src/`·`tests/Directory.Build.props` | 공통 설정을 가져오는 파일 |
| `nuget.config` | `Neo.*` 는 GitHub Packages, 나머지는 nuget.org (패키지 출처 고정) |
| `clients/` | npm 워크스페이스 (`.npmrc` 가 `@neoletsgitit/*` 를 GitHub Packages 에서 받음) |
| `scripts/new-service.ps1`, `scripts/add-migration.ps1`, `scripts/update-neo.ps1` | 서비스 만들기, 4개 엔진 EF 마이그레이션 추가, 프레임워크 버전 올리기 |
| `docker-compose.yml`, `.env.example` | 로컬 인프라 (SQL Server, MariaDB, PostgreSQL, MySQL, Redis, RabbitMQ, Mailpit, MinIO, Azurite, Aspire 대시보드) |
| `.github/workflows/ci.yml` | 빌드·테스트·취약점 검사, TS 클라이언트 검사 |
| `.github/workflows/expo-release.yml` | Expo 앱 배포 (EAS Build → Submit, `expo-<앱>-v*` 태그) — Neo.net 저장소와 같은 파일 |

`neo-service` 는 Neo.net 저장소 안에서와 같은 서비스를 만듭니다. 차이는 프레임워크를 참조하는 방식뿐입니다.

| | Neo.net 저장소 (`framework=source`) | 다른 저장소 (`framework=package`) |
|---|---|---|
| C# | `<ProjectReference Include="..\..\..\Framework\Neo.Web\Neo.Web.csproj" />` | `<PackageReference Include="Neo.Web" />` |
| TS | `"@neo/client": "*"` (워크스페이스) | `"@neo/client": "npm:@neoletsgitit/client@^1.2.0"` (별칭) |
| Dockerfile | `src/Framework` 복사 | `nuget.config` 복사, 토큰은 `--secret` 으로 받음 |

`new-service.ps1` 이 `src/Framework` 가 있는지 보고 자동으로 고릅니다. TS 별칭 덕분에 서비스 코드의 `import { neoFetch } from "@neo/client"`, `import { useServerErrors } from "@neo/react"` 는 두 저장소에서 똑같습니다.

`@neo/react` 는 `@neo/client`·`@neo/i18n`·`@neo/ui` 를 **peer** 로 씁니다. 설정을 담는 `@neo/client` 가 한 벌만 있어야 하기 때문입니다. 받는 저장소의 별칭이 그 peer 를 채우므로, `@neo/react` 를 쓰는 앱은 `@neo/client`·`@neo/i18n` 별칭도 함께 둡니다 (템플릿이 넣어 줍니다).

`@neo/react-native` 는 거기에 `@neo/react` 와 Expo 모듈(`expo-secure-store`, `expo-web-browser`, `expo-linking`, `expo-constants`)도 peer 로 씁니다. Expo 모듈은 앱의 Expo SDK 버전과 맞아야 하므로 앱이 설치한 것을 그대로 씁니다.

`@neo/game-client` 는 다른 `@neo/*` 에 의존하지 않습니다 (React · `@neo/client` 없음). 실시간(`@neo/game-client/realtime`)을 쓰는 쪽만 `@microsoft/signalr`(MessagePack 은 `@microsoft/signalr-protocol-msgpack`)을 설치합니다 — 둘 다 선택 peer 입니다. `new-service.ps1 -TsClient` 로 만든 `@neo/<name>-game` 패키지는 템플릿이 별칭을 넣어 줍니다.

### 1.3 CI 와 Docker

- **CI**: `ci.yml` 이 `NEO_PACKAGES_TOKEN` 을 `secrets.NEO_PACKAGES_TOKEN || secrets.GITHUB_TOKEN` 으로 넣습니다.
  - 같은 조직의 저장소: 각 패키지 설정 → **Manage Actions access** 에 저장소를 추가합니다. 그러면 `GITHUB_TOKEN` 으로 됩니다.
  - 그 밖의 저장소: `read:packages` PAT 를 저장소 비밀값 `NEO_PACKAGES_TOKEN` 으로 등록합니다.
- **Docker**: 토큰이 이미지에 남지 않도록 BuildKit secret 으로 넘깁니다.

```bash
docker build --secret id=neo_packages_token,env=NEO_PACKAGES_TOKEN -f src/Services/Orders/Neo.Orders.Web/Dockerfile -t orders-web .
```

### 1.4 프레임워크 버전 올리기

```powershell
./scripts/update-neo.ps1 -Version 1.3.0
dotnet build; dotnet test        # 확인 후 커밋
```

이 스크립트는 다음을 차례로 합니다.
1. `Neo.Templates` 1.3.0 을 설치합니다.
2. `NeoVersion` 을 바꿉니다.
3. `clients/**/package.json` 의 별칭 버전을 바꿉니다.
4. `build/`·`Directory.Build.props`·`dotnet-tools.json`·스크립트를 새 템플릿에서 다시 가져옵니다 (생성기 `neo-codegen` 도 같은 버전이 됩니다).
5. 엔티티 모델(`model/*/neo-codegen.json`)이 있으면 새 생성기로 다시 생성합니다.
6. 서비스 TS 설정을 새 템플릿과 비교합니다 — `clients/packages/<서비스>-api` 의 `orval.config.ts` · `tsconfig.json` · `src/fetcher.ts` · `i18n.ts` · `index.ts`, 앱의 `vite.config.ts` · `metro.config.js` · `tsconfig.json`. 서비스를 만들 때 복사한 저장소 코드라 바꾸지 않고, 새 템플릿으로 같은 서비스(웹 · 앱 · 포트)를 임시로 만들어 **다른 파일을 알려 줍니다** (공백 · 줄바꿈 차이는 무시). 템플릿 것은 `artifacts/neo-update/<버전>/` 에 두므로 `git diff --no-index` 로 비교합니다. 새 기능 설정(예: orval `headers: true`)이 빠진 것을 찾는 용도입니다.
   `-UpdateClientConfig` 를 주면 템플릿 것으로 바꾸고 biome 로 서식을 맞춘 뒤 TS 클라이언트를 다시 생성합니다 — 손으로 고친 부분은 `git diff` 로 확인해 되살립니다.
7. `npm install` 을 실행합니다.

외부 패키지 버전(`build/Neo.Packages.props`)도 프레임워크와 함께 맞춰집니다. 메이저 버전(1.x → 2.x)을 올릴 때는 GitHub Release 의 변경 내역에서 깨지는 변경을 먼저 확인합니다.

---

## 2. 배포하기 (Neo.net 저장소)

### 2.1 릴리스

```bash
git tag framework-v1.2.0
git push origin framework-v1.2.0
```

`.github/workflows/publish-framework.yml` 이 다음을 차례로 실행합니다.
1. `Neo.Framework.slnf`(프레임워크 + 프레임워크 테스트)만 빌드와 테스트 (경고 = 오류) — 샘플 서비스는 빌드하지 않는다
2. `scripts/pack-framework.ps1` 로 패키지 만들기
3. `scripts/test-consumer.ps1` 로 소비자 저장소 시험
4. GitHub Packages 에 NuGet·npm 올리기
5. GitHub Release 만들기 (변경 내역 자동 작성, 패키지 첨부)

수동 실행(`workflow_dispatch`)으로 `1.3.0-preview.1` 같은 미리보기 버전도 올릴 수 있습니다. 이때 npm 에는 `next` 태그가 붙습니다.

> `v*` 태그는 `release.yml`(Heroes 앱 운영 배포)이 씁니다. 프레임워크 릴리스는 반드시 `framework-v*` 를 씁니다.

### 2.2 로컬에서 미리 시험

```powershell
./scripts/pack-framework.ps1 -Version 1.2.0-local     # → artifacts/nuget/*.nupkg, artifacts/npm/*.tgz
./scripts/test-consumer.ps1  -Version 1.2.0-local     # 임시 폴더에 neo-solution + 서비스 3개 (React+Expo · Blazor+모델(SP) · 모델(EF)) → 마이그레이션 도우미 → 빌드·테스트
```

`test-consumer.ps1` 은 받는 쪽 사용 흐름을 그대로 재현합니다. 차이는 패키지를 GitHub Packages 대신 `artifacts/` 에서 가져온다는 점뿐입니다.
- 받는 저장소의 `nuget.config` 는 `artifacts/nuget` 폴더를 가리키게 바꿉니다.
- npm 은 `new-service.ps1 -LocalPackages artifacts` 로 `.tgz` 를 씁니다.
- EF 서비스(Memos)에서는 배포본의 `scripts/add-migration.ps1` 도 돌려 봅니다: 바뀐 것이 없으면 막는지, 필드를 더하면 4개 엔진에 `AddColumn` 마이그레이션이 생기는지, `-Remove` 뒤 Migrations 폴더가 바이트 단위로 처음과 같은지 확인하고 모델을 되돌립니다.

CI 의 `Framework packages` 작업이 PR 마다 이 시험을 실행합니다.

### 2.3 버전 규칙 (SemVer)

| 바뀐 것 | 버전 |
|---|---|
| 공개 API 삭제·이름 변경·동작 변경, 설정 키 변경, 대상 프레임워크·EF 메이저 변경 | **메이저** (2.0.0) |
| 기능 추가 (기존 코드는 그대로 동작) | 마이너 (1.3.0) |
| 버그 수정 | 패치 (1.2.1) |

- 공개 API 는 다음을 모두 포함합니다.
  - `public` 타입과 멤버
  - 설정 키(`Neo:*`)
  - 오류 코드(`Error.Code`)
  - 다국어 키
  - HTTP 경로
- 오류 코드와 HTTP 경로는 TS 클라이언트가 의존하므로 바꾸면 메이저입니다.
- EF Core 는 9.x 로 묶여 있습니다. Pomelo(MariaDB)가 EF 10 을 지원하면 올리는데, 받는 저장소도 함께 올려야 하므로 메이저 변경으로 다룹니다.

### 2.4 무엇이 어디서 오는가

| 파일 | 원본 |
|---|---|
| `templates/neo-solution/*` | 소비자 저장소에만 있는 파일 (README, nuget.config, .npmrc, CI, compose …) |
| `build/Neo.Common.props`, `Directory.Packages.props`(→ `build/Neo.Packages.props`), `src`·`tests/Directory.Build.props`, `dotnet-tools.json`, `scripts/new-service.ps1`, `scripts/add-migration.ps1`, `clients/{turbo,tsconfig.base,biome}.json`, `.github/workflows/expo-release.yml` | 이 저장소의 파일을 `pack-framework.ps1` 이 그대로 복사합니다. 두 저장소의 빌드 규칙이 같아집니다 |
| `templates/neo-service/*` | 그대로 (`framework` 선택지로 소스/패키지 참조) |
| `src/Framework/PACKAGE.md` | NuGet 패키지의 README |

새 프레임워크 프로젝트는 `src/Framework/<그룹>/` 에 두고 `templates/neo-solution/Directory.Packages.props` 에 `PackageVersion` 줄을 추가해야 합니다 (빠뜨리면 `pack-framework.ps1` 이 실패하며 알려 줍니다). `Neo.Framework.slnf` 에도 추가합니다 (빠뜨리면 `FrameworkStructureTests` 가 실패). 전체 절차는 [ARCHITECTURE §1.2](ARCHITECTURE.md#12-프레임워크에-기능-추가하기). 프레임워크 테스트(`tests/Framework`)는 샘플 서비스(`src/Services`)를 참조하지 않습니다 — 웹·회원 동작은 `tests/Framework/Neo.Identity.TestHost` 로 검증합니다.

---

## 3. Expo 앱 배포 (EAS)

Expo 앱은 Expo 클라우드(EAS)에서 빌드·서명하고 스토어로 올립니다. Mac 이 없어도 iOS 빌드가 됩니다. 워크플로 `.github/workflows/expo-release.yml` 은 두 저장소에 똑같이 있고, 앱 폴더 이름만 다릅니다.

```
expo-heroes-mobile-v1.2.0 태그 → EAS Build (production, Android·iOS) → EAS Submit → Google Play internal(초안) / TestFlight
수동 실행 (앱·플랫폼·프로필)  → preview = 내부 배포용 APK·Ad hoc (expo.dev 의 설치 링크·QR) / production
```

| 항목 | 내용 |
|---|---|
| 프로필 | 각 앱의 `eas.json`: `preview`(내부 배포, Android APK), `production`(스토어용, 빌드 번호 자동 증가) |
| 버전 | 표시 버전 = `app.json` 의 `version` (태그 버전과 같아야 함), 빌드 번호 = EAS 가 관리 (`appVersionSource: remote`) |
| 서버 주소 | `EXPO_PUBLIC_API_URL` 을 EAS 환경 변수로 넣는다 (환경 `preview`·`production`). 없으면 개발 서버 PC 의 주소 |
| 서명 키 | EAS 가 만들고 보관 (Android 키스토어, iOS 인증서·프로필). GitHub 에는 `EXPO_TOKEN` 하나만 |
| 워크플로 | 빌드를 맡기고 바로 끝남(`--no-wait`). 결과·설치 링크는 실행 요약과 expo.dev 에 |

처음 한 번 (앱마다):

```powershell
cd clients/apps/heroes-mobile
npx eas-cli login
npx eas-cli init                      # app.json 에 extra.eas.projectId 추가 → 커밋
npx eas-cli credentials               # 플랫폼별 서명 키 생성 (EAS 보관)
npx eas-cli env:create --environment production --name EXPO_PUBLIC_API_URL --value https://heroes.example.com --visibility plaintext
npx eas-cli env:create --environment preview --name EXPO_PUBLIC_API_URL --value https://staging.example.com --visibility plaintext
```

- **GitHub**: 저장소 비밀값 `EXPO_TOKEN` (expo.dev → Account settings → Access tokens).
- **Google Play**: 앱 생성, **첫 빌드는 콘솔에서 직접 업로드**(그 뒤부터 API 제출 가능), 서비스 계정 키(JSON)를 `eas credentials` → Android → Google Service Account 로 등록.
- **App Store**: App Store Connect 에 앱 레코드, API 키를 `eas credentials` → iOS 로 등록, `eas.json` 의 `submit.production.ios.ascAppId` 에 앱 ID.
- **다른 저장소(패키지 참조)**: EAS 서버도 `npm install` 을 하므로 GitHub Packages 토큰이 필요합니다 — `npx eas-cli env:create --environment production --name NEO_PACKAGES_TOKEN --value <read:packages PAT> --visibility secret` (preview 도 같이).
- **앱 식별자**: `app.json` 의 `ios.bundleIdentifier`·`android.package`·`scheme` 을 실제 값으로 바꾸고, 서버 `Neo:Identity:MobileRedirectUris` 에 `<scheme>://auth` 를 넣습니다.
- 기기에서 바로 받아 보기: 수동 실행에서 `preview` → 끝나면 expo.dev 빌드 페이지의 QR 로 설치 (iOS 는 `eas device:create` 로 기기 등록 필요).

## 4. 알아둘 점

- **토큰**: GitHub Packages 는 공개 패키지도 받을 때 인증이 필요합니다. 누구나 토큰 없이 받게 하려면 nuget.org·npmjs.com 에 올려야 합니다. 이 경우 `@neo` 같은 이름을 확보해야 하고, `nuget.config`·`.npmrc`·별칭 설정을 바꿔야 합니다.
- **디버깅**: 패키지 DLL 에는 PDB 가 들어 있고 SourceLink 로 GitHub 소스를 가리킵니다. Visual Studio 에서 "Just My Code" 를 끄면 프레임워크 코드로 들어가 디버깅할 수 있습니다.
- **프레임워크를 같이 고쳐야 할 때**: 소비자 저장소에서 프레임워크를 직접 고치지 않습니다. Neo.net 저장소에서 고치고 미리보기 버전(`1.3.0-preview.1`)을 올려 시험한 뒤 정식 버전을 냅니다.
- **확인하지 않은 것**: 실제 GitHub Packages 업로드와 다운로드(첫 `framework-v*` 태그에서 처음 실행됨), 다른 조직 저장소의 토큰 설정, Docker `--secret` 빌드, 실제 EAS 빌드·제출(Expo 계정·`projectId`·스토어 계정이 있어야 처음 실행됨).
