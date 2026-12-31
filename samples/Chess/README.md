# Neo Chess — 샘플 게임

두 사람이 실시간으로 두는 체스. 프레임워크의 로그인 · 실시간 · 프레즌스 위에 "서버가 판정하는 턴제 대국"을 얹은 예시다.
서버는 ASP.NET Core + 파일 SQLite (설치 없이 실행), 클라이언트는 Godot 4 .NET + C# SDK. 그래픽은 원과 글자뿐이다.

| 기능 | 프레임워크 | 샘플에서 |
| --- | --- | --- |
| 게스트 로그인 | Neo.Identity (`Neo:Identity:Guest`) · SDK `LoginAsGuestAsync` | 처음 실행하면 기기 자격으로 가입, 다음부터 같은 계정 (`--profile` 마다 다른 계정) |
| 방 · 빠른 대전 | REST (`MapChessApi`) | 방 만들기 → 6자리 코드로 들어가기, 빠른 대전(가장 오래 기다린 공개 방에 앉고, 없으면 만든다) |
| 실시간 대국 | Neo.Realtime (`NeoHub` · 그룹) · SDK `NeoRealtimeConnection` | 수 · 기권을 허브로 보내고, 바뀐 대국(`chess.game`)을 두 사람 모두에게. 서버가 차례 · 합법성 · 체크 · 체크메이트 · 스테일메이트 · 50수 · 기물 부족을 판정 |
| 동시 수정 | `ExecuteUpdate … where Ply == 보낸 수 번호` | 같은 수 번호에 두 번 들어와도(두 연결 · 두 서버) 한 수만. 어긋나면 `out_of_sync` 와 함께 지금 상태 |
| 재접속 후 복구 | 수 목록이 DB 에 · `GET api/chess/games/current` | 앱을 다시 켜면 두던 대국을 찾아 다시 구독하고 이어 둔다. SignalR 자동 재연결 뒤에도 다시 구독 (`ChessSession`) |
| 중복 접속 kick | `Neo:Realtime:DuplicateConnections = KickPrevious` | 같은 계정으로 다시 접속하면 앞 연결에 `neo.kicked`("duplicate") |
| 접속자 목록 · 수 | 프레즌스 (`GetOnlineUsersAsync`) · `MapNeoPresenceEndpoints` · SDK `neo.Presence` | 허브 `OnlinePlayers`(이름 포함), 접속 · 퇴장 알림(`neo.presence`)으로 새로 고침 |

체스 규칙은 **직접 구현**했다 (`Neo.Chess.Shared/ChessRules.cs`, 외부 라이브러리 없음). 서버와 클라이언트가 같은 코드를 쓴다 —
클라이언트는 둘 수 있는 칸을 미리 보여 주는 데만 쓰고, 판정은 서버가 한다. 수는 UCI(`e2e4`, 승격 `e7e8q`), 국면은 FEN.
캐슬링 · 앙파상 · 승격 · 50수 · 기물 부족을 다루고, 3회 반복 무승부는 다루지 않는다 (샘플 — 필요하면 수 목록으로 국면 해시를 세면 된다).
규칙은 알려진 수 생성 수(perft — 시작 국면 깊이 4, "Kiwipete" 등 5개 국면)로 검증한다.

## 실행

```powershell
# 1) 서버 (http://localhost:5070, Swagger: /swagger)
dotnet run --project samples/Chess/Neo.Chess.Server --urls http://localhost:5070

# 2) 클라이언트 — Godot 4.7 .NET 편집기에서 samples/Chess/godot 를 열고 실행 (F5)
#    또는 명령줄에서 (처음 한 번 --import). 두 사람은 창 두 개를 서로 다른 --profile 로
godot --path samples/Chess/godot --import --headless
godot --path samples/Chess/godot -- --server=http://localhost:5070 --profile=alice
godot --path samples/Chess/godot -- --server=http://localhost:5070 --profile=bob
```

한 창에서 "방 만들기" → 코드를 다른 창의 "방 코드"에 넣고 "들어가기" (또는 두 창 모두 "빠른 대전"). 만든 사람이 백이다.
기물을 누르면 둘 수 있는 칸에 점이 찍히고, 그 칸을 누르면 둔다 (승격은 퀸). 창을 닫았다 같은 `--profile` 로 다시 열면 대국이 이어진다.

### 헤드리스 검증 시나리오

클라이언트 두 개(백 · 흑)가 한 프로세스에서 실제 서버에 붙어 대국 한 판을 끝까지 둔다:
로그인 → 접속자 목록 · 수 → 방 만들기 · 코드로 들어가기 → 차례 · 불법 수 거절 → 수 동기화 →
백이 다시 접속(앞 연결 kick, 두던 대국 찾아 이어 두기) → 바보 메이트(`f2f3 e7e5 g2g4 d8h4`, 0-1) → 끝난 대국에 두기 거절 → 콜백이 메인 스레드.

```powershell
godot --path samples/Chess/godot --headless -- --scenario --server=http://localhost:5070
# [PASS] ... 21개, 마지막 줄 [RESULT] 21 passed, 0 failed — 종료 코드 0 = 모두 통과
```

화면 확인: `-- --shot=C:\temp\chess.png` 를 붙여 창 모드로 실행하면 1.5초 뒤 화면을 저장하고 끝난다.

### CI 테스트

`tests/Samples/Neo.Chess.Tests` — 규칙(perft · 체크메이트 · 스테일메이트 · 50수 · 기물 부족 · 캐슬링 · 앙파상 · 승격 · FEN)과
서버를 TestServer 로 띄워 C# SDK 두 개로 방 → 대국 → 재접속 복구 · kick → 메이트, 빠른 대전 → 기권. `dotnet test` 에 포함된다.

## 코드 둘러보기

| 파일 | 내용 |
| --- | --- |
| `Neo.Chess.Shared/ChessRules.cs` | 규칙: `ChessPosition`(FEN · 합법 수 · 두기 · 끝남 판정 · perft), `ChessMove`(UCI), `ChessGameReplay` |
| `Neo.Chess.Shared/ChessContracts.cs` | 경로 · 허브 메서드 · 이벤트 이름 · 오류 코드 · DTO (서버 · 클라이언트 · 테스트가 함께) |
| `Neo.Chess.Server/ChessGame.cs` | 저장(`ChessGameRecord`), 대국 규칙과 알림(`ChessService`), 허브(`ChessHub`), REST(`MapChessApi`) |
| `Neo.Chess.Server/Program.cs` | 프레임워크 조립 (Identity · Realtime · 프레즌스 엔드포인트) |
| `godot/ChessSession.cs` | SDK 를 감싼 플레이어 접속 — 재연결 뒤 다시 구독 |
| `godot/Main.cs` | 화면: 판(`BoardView`) · 버튼 · 접속자 |
| `godot/Scenario.cs` | 헤드리스 검증 시나리오 |

## SDK 를 써 보며 찾은 불편한 점

| # | 불편한 점 | 영향 | 상태 · 제안 |
| --- | --- | --- | --- |
| 1 | 실시간 재연결 뒤 **허브 그룹 구독이 사라진다** (새 연결 ID) — SDK 는 다시 구독할 자리를 주지 않는다 | 재연결 뒤 상대 수를 못 받는다. 게임이 `StateChanged == Connected` 를 보고 직접 다시 `Watch` 해야 했다 | 제안: SDK 에 `Reconnected` 이벤트(첫 연결과 구분), 또는 "연결될 때마다 부를 함수" 등록 (`OnConnected(async hub => …)`) |
| 2 | `InvokeAsync<T>` 는 서버 오류 · 연결 끊김을 **예외**로 던진다 (REST 는 `ApiResult`) | 게임 코드가 REST 와 허브에서 오류 처리를 두 가지로. 샘플은 허브 응답을 `ChessMoveResult(Accepted, Error, Game)` 로 감쌌다 | 제안: `TryInvokeAsync<T>` → `ApiResult<T>` (오류 코드 `realtime.disconnected` · `realtime.hub_error`) |
| 3 | 본문 없는 POST 가 응답을 받는 오버로드가 없다 | `PostAsync<object?, ChessGameDto>(path, null)` 로 써야 한다 | 제안: `PostAsync<TResponse>(path, options)` (Drop 샘플 #2 와 같은 항목) |
| 4 | 게스트에 표시 이름이 없다 (Clicker #2) | 상대 이름이 `guest-…` 로 보인다 | 그대로 — Clicker 샘플의 제안 |
| 5 | TestServer 에 허브로 붙는 코드가 테스트마다 반복된다 (Clicker #7) | 테스트 보일러플레이트 | 그대로 — Clicker 샘플의 제안 |

## 값과 글

- 글: 화면 `godot/localization/chess.ko.json`, 서버 `Neo.Chess.Server/Localization/chess-server.ko.json`. 체스 규칙 말고 조절할 값은 없다.
