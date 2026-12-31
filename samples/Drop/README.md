# Neo Drop — 샘플 게임 (낙하 블록 퍼즐)

위에서 떨어지는 조각을 돌리고 옮겨 줄을 채우면 지워지는 퍼즐이다. 이 샘플만의 규칙 · 조각 · 배색을 쓴다 (가로 9칸 · 세로 16칸, 3칸 조각 2개와 4칸 조각 4개).
Clicker(C# SDK · Godot)와 짝을 이루어 **TS SDK(`@neo/game-client`) · Cocos Creator** 쪽을 보여 준다.

| 기능 | 프레임워크 | 샘플에서 |
| --- | --- | --- |
| 게스트 로그인 | Neo.Identity · SDK `auth.restore()` / `loginAsGuest()` | 지난 세션을 이어가고, 없으면 기기 자격으로 게스트 (`sys.localStorage`) |
| 서버 검증 점수 | 게임 코드 (`DropRules.cs` · `DropRules.ts`) | 서버가 정한 시드 + 클라이언트의 입력 기록(L · R · C · D · H)을 서버가 처음부터 다시 두어 점수를 계산. 보낸 점수와 다르면 `drop.score_mismatch`(서버 계산값을 `extensions` 로), 둘 수 없는 기록 · 너무 빠른 제출도 거절 |
| 멱등 | `RequireIdempotency` · 원장 참조 ID | 결과 제출은 Idempotency-Key 필수 — 응답을 못 받아 같은 키로 다시 보내도 같은 응답, 보상은 판 ID 를 참조 ID 로 한 번만 |
| 요청 제한 | `Neo:Web:RateLimit` | 새 판 · 제출에 분당 30회 (429 + Retry-After) |
| 랭킹 | 게임 코드 (EF Core 쿼리) | 사용자별 최고 점수로 전체 / 오늘(UTC) 순위, 같은 점수는 같은 순위, 내 순위 |
| 보상 재화 | Neo.Economy (`ILedgerService`) · SDK `economy.getWallet()` | 지운 줄마다 5 coin + 점수 100점마다 1 coin (한 판 500 상한) |
| 실시간 | Neo.Realtime · SDK `NeoRealtimeConnection` · `presence.getOnlineCount()` | 접속자 수(접속 · 퇴장 알림 `neo.presence` 로 다시 읽기), 상위 10위 안의 새 최고 기록 알림 `drop.leaderboard`, 같은 계정 재접속 시 kick |

```
samples/Drop/
├─ Neo.Drop.Server/        # ASP.NET Core 서버 (파일 SQLite — 설치 없이). Cocos 웹 빌드가 있으면 / 에서 내준다
├─ cocos/                  # Cocos Creator 3.8 프로젝트
│  ├─ assets/scripts/game/ #   규칙 · 봇 (cc 없음 — Node 테스트도 같은 코드)
│  ├─ assets/scripts/      #   DropApi(계약) · DropSession(SDK 감싼 게임 동작, cc 없음) · DropMain(화면) · NeoCocos(어댑터 복사본)
│  └─ test/                #   규칙 테스트(CI) · 실제 서버 시나리오 (vitest, Node)
└─ fixtures/replays.json   # 입력 기록 → 점수. C# · TS 규칙 테스트가 함께 써서 두 규칙이 같은지 확인
tests/Samples/Neo.Drop.Tests   # CI: 규칙 일치 + 샘플 서버를 띄워 SDK 로 제출 · 랭킹 · 보상 · 요청 제한
```

## 실행

```powershell
# 1) 서버 (http://localhost:5090, Swagger: /swagger)
dotnet run --project samples/Drop/Neo.Drop.Server --urls http://localhost:5090
```

```powershell
# 2) 클라이언트 준비 — 저장소의 TS SDK 를 묶어(artifacts/npm) Cocos 프로젝트에 설치
./samples/Drop/cocos/setup.ps1
```

3. Cocos Creator 3.8.8 로 `samples/Drop/cocos` 를 열고 미리보기 (주소 `?api=http://localhost:5090`, 미리보기면 기본값이 그 주소), 또는 웹 빌드:

```powershell
& "C:\ProgramData\cocos\editors\Creator\3.8.8\CocosCreator.exe" --project samples/Drop/cocos --build "platform=web-desktop;debug=true"
```

빌드가 `samples/Drop/cocos/build/web-desktop` 에 생기면 서버가 같은 주소로 내준다 (`Drop:ClientPath`) — 서버를 다시 띄우고 http://localhost:5090/ 를 연다.

조작: ← → 이동 · ↑ 회전 · ↓ 한 칸 내림 · Space 바로 떨어뜨리기 · Q 이 판 끝내고 제출 · Enter 새 판 · Tab 전체 / 오늘 순위.
`?bot=1&pieces=40` 을 붙이면 봇이 조각 40개를 두고 제출한 뒤 `DROP_CHECK_OK` 를 콘솔에 찍는다 (검증용).

### 검증

```powershell
# 규칙 · 봇 테스트 (엔진 · 서버 없이 — CI 에서도 돈다)
cd clients; npx vitest run --config ../samples/Drop/cocos/vitest.config.mjs

# 실제 서버 시나리오 (서버를 띄운 뒤) — Cocos 화면과 같은 DropSession · 규칙 · 봇을 Node 에서
$env:NEO_DROP_URL="http://localhost:5090"; npx vitest run --config ../samples/Drop/cocos/vitest.config.mjs

# 서버 · SDK (CI)
dotnet test tests/Samples/Neo.Drop.Tests
```

시나리오는 게스트 로그인 · 허브 · 접속자 수 · 새 판 · 봇 30조각 · 부풀린 점수 거절(서버 계산값 확인) · 제출(점수 · 줄 · 보상 일치) · 같은 키 재전송 · 다른 키는 이미 제출 · 지갑 ·
전체 / 일간 순위 반영 · 다른 플레이어의 접속 알림 · 접속자 수 2 이상 · 그 플레이어의 점수가 순위표에 · 순위 변경 알림 · 같은 기기 재접속 kick 을 확인한다.

**확인한 환경**: Cocos Creator 3.8.8 웹 빌드를 서버가 내주고 헤드리스 Chrome 에서 `?bot=1` 자동 플레이 — 로그인 · 허브 · 접속자 수 · 서버 점수 일치 · 순위표 · 지갑 6/6.
Node 시나리오 통과, `Neo.Drop.Tests` 10/10. 네이티브(Android · iOS) 빌드는 확인하지 않았다 (docs/DEVICE_VERIFICATION.md).

## 코드 둘러보기

- 서버 `Neo.Drop.Server/DropGame.cs`
  - 새 판: 서버가 시드를 정해 판 행을 만든다 (클라이언트가 좋은 조각 순서를 고르지 못하게).
  - 제출: `DropEngine.Replay(seed, actions)` → 점수 비교 → 플레이 시간 검사(조각 수 × `rules.json` 의 `check.minMillisecondsPerPiece`) → `ExecuteUpdate … where SubmittedAtUtc == null` 로 한 번만 기록 → 원장 `LedgerOperation(userId, "drop.reward", gameId, [coin +n])`.
  - 순위: `GroupBy(UserId).Max(Score)`, 순위 = 내 최고 점수보다 높은 사용자 수 + 1.
- 클라이언트 `cocos/assets/scripts/DropSession.ts` — SDK 를 감싼 게임 동작. 제출은 새 멱등 키로 보내고, 네트워크 오류면 **같은 키로** 한 번 더.
  `DropMain.ts` — 씬이 뜨면 카메라 · 캔버스 · Graphics · Label 을 코드로 만들고(에디터 없이 파일만으로 유지하려는 것), 동작마다 판에 두고 기록에 붙인다. 중력도 기록(`D`)이라 서버가 같은 판을 다시 둔다.
- 서버 여러 대: Clicker 와 같다 (`Neo:Redis:ConnectionString`, 요청 제한 `Store = Redis`, DB 는 SQL Server · PostgreSQL 등).

## SDK 를 써 보며 찾은 불편한 점

✅ 는 이 샘플과 함께 고쳤다.

| # | 불편한 점 | 영향 | 상태 · 제안 |
| --- | --- | --- | --- |
| 1 | 오류 응답에 게임 API 가 덧붙인 값(예: 서버가 계산한 점수)을 SDK 가 버린다 — 정해진 몇 가지(재시도 시각 · 잔액 부족 등)만 읽는다 | 클라이언트가 "왜 거절됐는지"를 code 와 문구로만 안다 | ✅ C# `ApiError.Extensions`(`JsonElement`), TS `error.details.extensions` |
| 2 | C# SDK 에 본문 없는 POST 가 응답을 받는 오버로드가 없다 | `PostAsync<object?, DropGameDto>(path, null)` 처럼 쓴다 (TS 는 `post<T>(path)`) | 제안: `PostAsync<TResponse>(path, options)` — 기존 `PostAsync<TRequest>(path, body)` 와 형식 인자 하나짜리가 겹쳐 이름을 따로 (`PostForAsync` 등) 정해야 한다 |
| 3 | 저장소의 TS SDK 는 TS 소스로만 있어 Cocos 프로젝트가 바로 못 쓴다 | 묶은 tgz 를 설치하는 `setup.ps1` 을 따로 둬야 했다 | 제안: `clients` 에 `npm run pack:game-client` (한 패키지만 빠르게) — 지금은 `pack-shared.mjs` 가 모든 패키지를 묶는다 |
| 4 | 랭킹(최고 점수 · 순위 · 기간별)이 프레임워크에 없다 | 게임마다 GroupBy · 순위 쿼리를 쓴다. 사용자가 많으면 매번 집계라 느리다 | 제안: `Neo.Leaderboard` — Redis 정렬 집합 또는 DB 집계 테이블, 기간(일 · 주 · 시즌) · 내 순위 · 주변 순위 API 와 SDK |
| 5 | 게스트 표시 이름 없음 (Clicker #2 와 같다) | 순위표에 `guest-…` 가 보인다 | 제안은 Clicker README #2 |
| 6 | 서버 API 계약을 TS 로 손으로 옮긴다 (`DropApi.ts`) | C# DTO 와 어긋날 수 있다 | Clicker #3 과 같은 제안 — 동작 엔드포인트 정의에서 C# · TS 클라이언트 생성. 지금은 Swagger(`/swagger/v1/swagger.json`)에서 orval 로 만들 수 있다 |

## 값과 글

- 점수, 떨어지는 빠르기, 보상: `Neo.Drop.Server/rules.json`. 점수와 빠르기는 새 판과 함께 화면에 보내므로 서버만 다시 켜면 된다. 켜 둔 채로 다시 읽힐 수 있다 (docs/ARCHITECTURE.md 6.9). 하던 판은 시작할 때의 값으로 센다. 점수를 바꾸면 `fixtures/replays.json` 을 다시 만든다 (`NEO_DROP_WRITE_FIXTURES=1`).
- 글: 화면 `cocos/assets/scripts/DropText.ts`, 서버 `Neo.Drop.Server/Localization/drop-server.ko.json`.
