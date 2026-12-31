# Neo Clicker — 샘플 게임

클릭해서 골드를 모으고, 상점에서 물건을 사고, 다른 접속자의 활동을 실시간으로 보는 작은 게임이다.
Neo.net 의 게임 기능을 한 번에 써 본다:

| 기능 | 프레임워크 | 샘플에서 |
| --- | --- | --- |
| 게스트 로그인 | Neo.Identity (`Neo:Identity:Guest`) · SDK `LoginAsGuestAsync` | 처음 실행하면 기기 자격을 만들어 가입, 다음부터 같은 계정 |
| 실시간 | Neo.Realtime (`NeoHub`) · SDK `NeoRealtimeConnection` | 접속자 목록 · 수(프레즌스 — 서버가 여러 대여도 같은 값), 접속 · 퇴장 알림(`PresenceEvents` → SDK `PresenceChanged`), 활동 알림, 같은 계정 재접속 시 앞 연결 kick (`KickPrevious`) |
| 재화 원장 | Neo.Economy (`ILedgerService`) · SDK `neo.Economy` | 클릭 → 골드 지급, 구매 → 골드 차감 + 물건 지급을 한 작업으로, 잔액 부족 오류 |
| 멱등 | 원장 참조 ID · `RequireIdempotency` | 클릭 묶음 ID 로 재전송 안전, 구매는 Idempotency-Key 필수 |
| 요청 제한 | `Neo:Web:RateLimit` | 클릭 전송에 토큰 버킷 (429 + Retry-After) |

```
samples/Clicker/
├─ Neo.Clicker.Contracts/   # 경로 · DTO · 허브 메서드 이름 (netstandard2.1;net10.0 — 서버와 클라이언트가 함께)
├─ Neo.Clicker.Server/      # ASP.NET Core 서버 (파일 SQLite — 설치 없이 실행)
└─ godot/                   # Godot 4 .NET 클라이언트 (화면 + 헤드리스 검증 시나리오)
tests/Samples/Neo.Clicker.Tests   # CI: 샘플 서버를 띄워 SDK 로 같은 흐름을 확인
```

## 실행

```powershell
# 1) 서버 (http://localhost:5080, Swagger: /swagger)
dotnet run --project samples/Clicker/Neo.Clicker.Server --urls http://localhost:5080

# 2) 클라이언트 — Godot 4.7 .NET 편집기에서 samples/Clicker/godot 를 열고 실행 (F5)
#    또는 명령줄에서 (처음 한 번 --import)
godot --path samples/Clicker/godot --import --headless
godot --path samples/Clicker/godot -- --server=http://localhost:5080 --profile=player1
```

창을 두 개 띄우면(`--profile=player1`, `--profile=player2`) 서로의 활동과 접속자 목록이 실시간으로 보인다.
같은 `--profile` 로 두 개를 띄우면 같은 게스트 계정이라 먼저 띄운 창의 연결이 끊긴다.

### 헤드리스 검증 시나리오

```powershell
godot --headless --path samples/Clicker/godot -- --scenario --server=http://localhost:5080
```

새 게스트 계정으로 아래 29개 항목을 확인하고 `[PASS]`/`[FAIL]` 을 찍은 뒤 종료 코드(0 = 모두 통과)로 끝난다:
게스트 로그인 · 허브 연결 · 접속자 목록 · 수 · 다른 플레이어의 접속 · 퇴장 알림과 목록 반영 · 상점 · 클릭 묶음 3번 · 같은 묶음 재전송은 한 번만 · 실시간 활동 알림 ·
몰린 클릭에 429 + Retry-After · 구매 · 같은 멱등 키로 다시 사도 한 번만 · 지갑 · 잔액 부족(필요 · 보유) · 원장 기록 ·
같은 기기 자격 → 같은 계정 · 다른 접속이 앞 연결을 kick · 실시간 콜백이 메인 스레드에서.

**확인한 환경**: Godot 4.7.2 .NET (Windows, 헤드리스) — 실제 서버에 붙여 29/29 통과.

## 코드 둘러보기

- 모델 `model/Clicker.entity.xml` — 클릭 · 구매 **액션** 선언 (경로 · 입력 검증 · 출력 · 멱등 키 · 요청 제한, docs/ENTITY_CODEGEN.md §3.6).
  고친 뒤 `dotnet run --project tools/Neo.CodeGen -- generate samples/Clicker/model` — Contracts · Server(`Generated/`) · `Neo.Clicker.Client` 가 다시 생긴다 (테스트가 커밋과 같은지 본다)
- 서버 `Neo.Clicker.Server/ClickerGame.cs` — `ClickerActions` (생성 `IClickerActions` 구현) 의 두 메서드가 원장 작업 하나씩이다. 검증 · 인증 · 멱등 키 · 요청 제한은 생성 엔드포인트(`MapClickerActions`)가 한다.
  - 클릭: `LedgerOperation(userId, "clicker.click", batchId, [gold +n])` — 묶음 ID 가 참조 ID 라 재전송은 `Replayed`
  - 구매: `LedgerOperation(userId, "clicker.purchase", idempotencyKey, [gold -price, item +1])` — 잔액이 모자라면 아무것도 바뀌지 않고 409 + `assetCode` · `required` · `available`
- 클라이언트 `godot/ClickerSession.cs` — SDK 를 감싼 게임 동작 (`SignInAsync` · `SendClicksAsync` · `BuyAsync` · `WalletAsync`). 클릭 · 구매는 생성 클라이언트 `neo.ClickerActions()`.
  `godot/Main.cs` — 화면: 클릭을 0.5초마다 묶어 보내고, 429 면 Retry-After 만큼 쉬고, 네트워크 오류면 같은 묶음 ID · 같은 멱등 키로 한 번 더.
- 서버 여러 대: `Neo:Redis:ConnectionString` 을 주면 `AddNeoRedis` 가 프레즌스 · 멱등 키를, `Neo:Web:RateLimit:Store = Redis` 면 요청 제한도 서버 간에 나눈다.
  DB 는 SQL Server · PostgreSQL 등으로 바꾼다 (파일 SQLite 는 한 대용 — 연결 풀은 끈다, ARCHITECTURE §5.6).

## SDK 를 써 보며 찾은 불편한 점

샘플을 만들며 부딪힌 것들. ✅ 는 이 샘플과 함께 고쳤다.

| # | 불편한 점 | 영향 | 상태 · 제안 |
| --- | --- | --- | --- |
| 1 | 프레즌스(`IPresenceTracker`)가 "이 사용자가 접속 중인가"만 알려 주고 **접속자 목록 · 수를 주지 않는다** | 접속자 목록을 게임이 따로 모아야 했다 (서버 메모리 — 서버가 여러 대면 틀림) | ✅ `CountOnlineAsync` · `GetOnlineUsersAsync` (메모리 · Redis, 죽은 서버의 연결은 임대로 정리), `MapNeoPresenceEndpoints` · SDK `neo.Presence`, 접속 · 퇴장 알림 `neo.presence` (ARCHITECTURE §5.3) |
| 2 | 게스트 계정에 **표시 이름이 없다** (`UserDto.DisplayName` null) | 접속자 목록 · 활동에 GUID 가 보인다 | ✅ 게스트 로그인의 `DisplayName`(처음 가입할 때) · `PUT api/account/me/display-name`, 규칙 `Neo:Identity:DisplayName` · `IDisplayNameFilter` (ARCHITECTURE §5.4), SDK `LoginAsGuestAsync(name)` · `ChangeDisplayNameAsync` / TS `loginAsGuest(name)` · `changeDisplayName`. 샘플은 "손님1234" 로 가입하고 이름 바꾸기 칸 |
| 3 | CodeGen 클라이언트는 **CRUD 엔티티 전용** — 게임 동작 API(클릭 · 구매)는 생성되지 않는다 | `PostAsync<Req, Res>(경로 문자열)` 를 손으로 쓴다. 샘플은 CodeGen 을 쓰지 않았다 | ✅ 모델 파일의 액션 `<Action>` (docs/ENTITY_CODEGEN.md §3.6) — 클릭 · 구매가 `model/Clicker.entity.xml` 에서 입력 검증 · 엔드포인트 · `IClickerActions` · C# 클라이언트(`Neo.Clicker.Client`)로 생성된다 |
| 4 | Godot 의 `GodotMainThreadDispatcher` 는 **노드 스크립트**라 Autoload 로 쓰려면 프로젝트 안으로 파일을 복사해야 한다 (링크 · NuGet 으로는 안 됨) | 애드온 버전이 프로젝트마다 갈라진다 | ✅ SDK `QueueDispatcher`(엔진 중립) + 애드온 `NeoGodot.MainThread` — 노드가 아니라 링크로 가져오고, 처음 읽을 때 `SceneTree.ProcessFrame` 에 걸려 `_Process` 도 필요 없다 (`GodotMainThreadDispatcher` 는 `[Obsolete]`, 그대로 동작) |
| 5 | 핸들러가 Idempotency-Key 를 원장 참조 ID 로 쓰려면 헤더를 직접 읽어야 했다 | 헤더 이름 · 공백 처리를 매번 | ✅ `HttpContext.GetIdempotencyKey()` 추가 |
| 6 | 샘플 DTO(Contracts)에 System.Text.Json 소스 생성 컨텍스트가 없다 | Godot 데스크톱은 리플렉션으로 되지만, IL2CPP · AOT(Unity · iOS)에서는 `JsonTypeInfoResolvers` 에 컨텍스트를 넣어야 한다 | ✅ `ClickerJsonContext` (Contracts) — Godot 클라이언트 · 샘플 테스트가 `AllowReflectionSerialization = false` 로 쓴다. 템플릿 Contracts 에도 `StarterJsonContext`. 리플렉션을 끄고 돌리다 SDK 의 실시간 kick · 접속 알림이 컨텍스트에 없던 것을 찾아 고쳤다 |
| 7 | TestServer 에 허브로 붙으려면 `WebSocketFactory` · 쿼리 토큰 코드를 직접 써야 한다 (`tests/Samples` · `Neo.Client.Tests` 에 같은 코드) | 테스트 보일러플레이트 | 제안: `Neo.Testing` 에 `NewHub(server, client, path)` 도우미 |

## 값과 글

- 상점 가격과 클릭 한 번의 골드: `Neo.Clicker.Server/rules.json`. 바꾼 뒤 서버를 다시 켜거나, 켜 둔 채로 다시 읽힐 수 있다 (docs/ARCHITECTURE.md 6.9).
- 글: 화면 `godot/localization/clicker.ko.json`, 서버와 물건 이름 `Neo.Clicker.Server/Localization/clicker-server.ko.json`.
