# Neo Wander — MMORPG 존 서버 샘플

이어진 두 맵(초원 · 숲)과 파티 던전(동굴)을 돌아다니며 바닥의 골드를 줍고 몬스터를 사냥하는 온라인 월드. 다른 플레이어와 NPC 가 움직이는 것을 보고, 초원의 동쪽으로 계속 걸으면 로딩 없이 숲(서버를 나누면 다른 존 서버)이다.
Neo.net 의 월드 기능(docs/MMORPG_SERVER_DESIGN.md · ARCHITECTURE §5.7)을 한 번에 써 본다:

| 기능 | 프레임워크 | 샘플에서 |
| --- | --- | --- |
| 게스트 로그인 | Neo.Identity · SDK `LoginAsGuestAsync` | 처음 실행하면 기기 자격으로 가입, 다음부터 같은 계정 |
| 캐릭터 | `MapNeoWorldCharacterEndpoints` · SDK `NeoWorld.ListCharactersAsync` · `CreateCharacterAsync` | 계정당 4개, 이름 고유 (`world.name_taken`) |
| 입장 | 티켓(`api/world/enter`) → 존 서버 TCP 7777 · WebSocket `/world` · SDK `EnterAsync` | 저장된 맵 · 위치로 |
| 틱 · 시야 | 존 액터 20Hz · 그리드 AOI · 델타 | 가까운 플레이어 · NPC · 골드만 받는다 |
| 이동 | 클라이언트 예측 + 서버 검증 (`MoveInput` · `MoveAck`) · SDK `MovementPredictor` | 장애물(나무)에 막히면 서버 위치로 되돌림 |
| 보간 | SDK `WorldEntities.TryGetRenderPosition` (2틱 뒤를 그린다) | 다른 플레이어 · NPC 가 부드럽게 |
| 골드 줍기 | 존 `GoldPickups` → `GoldPickup` 메시지 → `IWorldEconomy.AddGold` → 원장(Neo.Economy) 10초 묶음 | 지갑 = 원장 잔액 |
| 심리스 경계 | `Neo:World:Continents` — 경계 너머가 보이고(전투 · 주변 채팅 · 거래도), 걸어서 넘는다. 다른 서버면 SDK 가 미리 두 번째 연결을 붙여 두었다가 바꾼다 · SDK `ZoneCrossed` · `Crossings` | 초원 ↔ 숲 (x = 192). `Wander:SplitMaps = true` 면 서버 사이의 경계 |
| 존 이동 | 출구(`Exits`) → 같은 서버면 맵만, 다른 서버면 `Transfer` → SDK 가 알아서 다시 연결 | 숲 ↔ 동굴 |
| 재접속 · kick | 재접속 유예 20초 · 같은 계정의 다른 접속은 앞 연결 kick | SDK `Reconnecting` · `Kicked` 이벤트 |
| 저장 | 캐릭터 지연 저장(30초) · 퇴장 때 저장 | 다시 들어오면 나간 자리에서 |
| 사냥 (M6) | 탭 타깃 전투 `Neo:World:Combat` — 타깃 · 스킬 · 쿨다운 · 몬스터 AI · 경험치 · 드롭(원장) · 장비 · SDK `Combat` · `SelectTarget` · `UseSkill` · `Equip` | 초원 슬라임(먼저 덤비지 않음) · 숲 늑대(가까이 가면 덤빔), 나무 검 · 가죽 갑옷 · 슬라임 젤리 |
| 채팅 | `ChatSend` → 주변(시야 반경) · 존 전체 · 귓속말(다른 존 서버도) · 파티 · SDK `Say` · `SayToZone` · `Whisper` · `SayToParty` | 샘플 필터 `WanderChatFilter` — `Wander:Chat` 의 가릴 낱말은 별표, 막을 낱말은 거절 |
| 파티 (M7) | `Neo:World:Party` — 이름 초대(다른 존 서버도) · 수락 · 떠남 · 강퇴 · 위임 · 분배 규칙 · 파티원 위치/HP · 경험치 나누기 · SDK `Party` · `InviteToParty` | 오른쪽 아래 파티 패널, `/p` 파티 채팅, 지도에 파티원 초록 테두리 |
| 퀘스트 (M8) | `Neo:World:Quests` — NPC 둘 · 퀘스트 넷(처치 · 모으기 · 대화, 선행 · 레벨 · 반복), 진행은 캐릭터 진행(JSON)에, 반납 = 원장 작업 하나 · SDK `Quests` · `TalkToNpc` · `AcceptQuest` · `TurnInQuest` | 시작점 남쪽의 장로 하나 (보라 네모) — 가까이 가서 T, 오른쪽 끝 퀘스트 추적기 |
| 거래 (M8) | `Neo:World:Trade` — 같은 존의 두 사람, 이름 신청 · 제안 · 잠금 · 확정 → 원장 작업 하나로 주고받기 · SDK `Trade` · `RequestTrade` · `OfferTrade` · `LockTrade` · `ConfirmTrade` | 오른쪽 끝 거래 창 (8m 안, 늑대 송곳니는 거래 불가) |
| 길드 (M9) | `Neo:World:Guild` — 이름으로 만들기(5 골드 — 원장) · 초대(다른 존 서버도) · 등급(길드장 · 간부 · 길드원) · 넘기기 · 강퇴 · 해산, 길드원 접속 상태 · 길드 채팅 · 금고(원장) · SDK `Guild` · `CreateGuild` · `InviteToGuild` · `DepositToGuild` | 맨 오른쪽 길드 패널, `/g` 길드 채팅 |
| 계정 창고 (M9) | `Neo:World:Storage` — 같은 계정의 캐릭터가 함께 쓰는 50칸, 넣기 · 꺼내기 = 원장 작업 하나, 캐릭터 귀속은 못 넣음 · SDK `Storage` · `OpenStorage` · `DepositToStorage` · `WithdrawFromStorage` | 초원 시작점 동쪽 · 숲 서쪽 도착점 북쪽의 창고지기(청록 네모) — 가까이 가서 B. 늑대 송곳니는 계정 귀속(창고 가능), 장로의 부적(슬라임 퇴치 보상)은 캐릭터 귀속 |
| 우편 (M10) | `Neo:World:Mail` — 이름으로 골드 · 아이템을 보낸다 (접속하지 않은 캐릭터에게도, 한 통 1 골드), 첨부는 원장이 맡아 둔다 · SDK `Mail` · `SendMail` · `ClaimMail` | 우편함(하늘색 네모, 초원 시작점 북서쪽 · 숲 도착점 북쪽) 옆에서 M |
| 경매장 (M10) | `Neo:World:Auction` — 올리기(1 골드) · 이름으로 찾기 · 입찰 · 즉시 구매 · 거두기, 팔리면 수수료 5%, 물건 · 대금 · 환불은 우편으로 · 모든 존 서버가 같은 경매장 · SDK `Auction` · `SearchAuctions` · `BidAuction` | 경매인(금색 네모, 우편함 옆) 옆에서 N. 기간 1분은 정산을 바로 보려고 넣은 것 |
| 던전 (M7) | 출구 `Instance: Party` · 맵 `InstanceOnly` — 파티장이 열고 파티원은 같은 인스턴스, 비면 닫힘 (`Neo:World:Instances`) | 숲 서쪽 도착점 바로 남쪽의 동굴 입구 → 늑대 굴, 나가면(로그아웃 포함) 동굴 입구 앞 |

```
samples/World/
├─ Neo.Wander.Server/   # 게이트웨이 + 존 서버 한 프로세스 (파일 SQLite — 설치 없이 실행), 수치 API api/wander/stats
├─ godot/               # Godot 4 .NET 클라이언트 — 위에서 본 2D 지도 (모든 기능의 헤드리스 검증 시나리오)
└─ godot3d/             # Godot 4 .NET 클라이언트 — 쿼터뷰 3D (아래 "3D 클라이언트")
tests/Samples/Neo.Wander.Tests   # CI: 샘플 서버를 실제 포트로 띄워 SDK 로 같은 흐름 (TCP · WebSocket · 서버 두 대)
tools/Neo.World.Bots             # 봇 · 부하 도구
```

## 실행

```powershell
# 1) 서버 — HTTP http://localhost:5090 (Swagger /swagger), 존 TCP 7777, WebSocket ws://localhost:5090/world
dotnet run --project samples/World/Neo.Wander.Server --urls http://localhost:5090

# 맵 2(숲) · 3(동굴)을 두 번째 존 서버로 (같은 프로세스, TCP 7778 · http://localhost:5091) — 초원과 숲의 경계가 서버 사이의 경계가 된다
$env:Wander__SplitMaps="true"; dotnet run --project samples/World/Neo.Wander.Server --urls http://localhost:5090

# 이동을 UDP 로 (선택, UDP 7777. 맵을 나누면 두 번째 서버는 7778) — 막힌 망에서는 저절로 TCP
$env:Neo__World__Udp__Port="7777"; dotnet run --project samples/World/Neo.Wander.Server --urls http://localhost:5090

# TCP 를 TLS 로 (선택) — 개발용 자체 서명 인증서. 클라이언트에는 그 지문을 준다 (공인 인증서면 지문은 필요 없다)
$pfx = "$env:TEMP\wander.pfx"; dotnet dev-certs https --export-path $pfx --password dev
$env:Neo__World__TlsCertificatePath=$pfx; $env:Neo__World__TlsCertificatePassword="dev"; dotnet run --project samples/World/Neo.Wander.Server --urls http://localhost:5090
$cert = [Security.Cryptography.X509Certificates.X509Certificate2]::new("$env:TEMP\wander.pfx", "dev")   # 다른 창에서
$pin = [BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($cert.RawData))
godot --path samples/World/godot -- --server=http://localhost:5090 "--tls-pin=$pin"                       # 봇은 --tls-pin $pin

# 2) 클라이언트 — Godot 4.7 .NET 편집기에서 samples/World/godot 를 열고 실행 (F5), 또는 (처음 한 번 --import)
godot --path samples/World/godot --import --headless
godot --path samples/World/godot -- --server=http://localhost:5090 --profile=player1
```

캐릭터를 만들고 "들어가기" → 방향키 · WASD 로 걷는다. 노란 점이 골드, 주황이 NPC, 빨강이 몬스터, 파랑이 다른 플레이어.
사냥: 몬스터를 클릭하거나 Tab(가장 가까운 몬스터)으로 타깃 → 다가가서 1 공격 · 2 강타 (오른쪽 스킬 바에 쿨다운). 쓰러지면 R 로 부활.
오른쪽 위는 레벨 · HP · 경험치 · 타깃 HP, 아래는 가방(I) — 아이템을 두 번 누르면 낀다 · 뺀다 (장비는 공격력 · 방어력 · 최대 HP 에 더해진다).
창을 두 개(`--profile=player1`, `--profile=player2`) 띄우면 서로 움직이는 것이 보인다. `--websocket` 을 주면 TCP 대신 WebSocket.
왼쪽 아래 채팅 칸: 그냥 쓰면 주변, `/z 내용` 은 존 전체, `/w 이름 내용` 은 귓속말 (서버를 나눴으면 숲에 있는 사람에게도), `/p 내용` 은 파티.
파티: 오른쪽 아래에 이름을 넣고 "초대" → 상대 창에 "수락 · 거절". 파티원 줄은 HP · 어느 맵(던전이면 표시)에 있는지, 파티장이 두 번 누르면 파티장을 넘기고 Shift 를 누른 채면 내보낸다.
퀘스트: 시작점 바로 남쪽의 장로 하나(지도의 보라 네모)에게 가까이 가서 T → 오른쪽 끝에 받을 수 있는 퀘스트 · 반납할 퀘스트, 두 번 눌러 받기 · 반납. 추적기는 목표별 진행(슬라임 3/5 등), 다 채우면 ✔ · 반납할 NPC 에 노란 테두리, Shift + 두 번 누르면 버린다.
슬라임 퇴치 → 젤리 모으기(되풀이) → 숲의 사냥꾼(레벨 2, 숲의 사냥꾼 보리와 대화) → 늑대 사냥(늑대 3 + 늑대 송곳니 2).
거래: 오른쪽 끝에 이름을 넣고 "신청"(8m 안) → 상대 창에 "수락 · 거절". 골드를 적고, 가방(I)에서 아이템을 고른 뒤 "+ 가방에서 고른 것", 내 제안 줄을 두 번 누르면 뺀다. 둘 다 "잠금" 하면 "확정" — 둘 다 확정하면 원장에서 한 번에 주고받는다. 제안을 바꾸면 상대의 잠금이 풀린다.
우편 · 경매: M 으로 우편 창 — 받는 사람 · 제목을 쓰고 골드 · 가방에서 고른 아이템을 붙여 보낸다, 온 우편은 골라서 "첨부 받기". N 으로 경매 창 — 가방에서 고른 아이템을 시작가 · 즉시 구매가 · 기간을 정해 올리고, 찾은 경매에 입찰 · 즉시 구매. 산 물건과 판 대금은 우편함에서 받는다.
던전: 숲 서쪽 도착점 바로 남쪽의 동굴 입구로 들어간다. 파티면 파티장이 먼저(파티원이 먼저 가면 "파티장이 먼저"), 파티가 없으면 혼자 쓰는 동굴.

### 3D 클라이언트 (쿼터뷰)

```powershell
dotnet build samples/World/godot3d
godot --path samples/World/godot3d --import --headless        # 처음 한 번 (모델 들여오기)
godot --path samples/World/godot3d -- --server=http://localhost:5090 --profile=player1
```

2D 클라이언트와 같은 서버 · 계정 · 캐릭터를 쓴다 (`--profile` 이 같아도 Godot 프로젝트가 달라 저장 폴더가 다르다 — 게스트 계정은 따로 생긴다).

| 조작 | |
| --- | --- |
| 왼쪽 클릭 | 바닥 = 걸어가기 (누르고 있으면 따라간다, 장애물은 돌아간다) · 몬스터 = 쫓아가 쓰러질 때까지 공격 · NPC = 다가가 용건 열기 |
| WASD · 방향키 / 휠 | 화면 방향으로 걷기 / 카메라 거리 |
| 1 · 2 · Tab · R | 공격 · 강타 · 가까운 몬스터 타깃 · 부활 |
| I · Q · P · G · M · N | 가방 · 퀘스트/거래 · 파티 · 길드/창고 · 우편 · 경매 창 |
| T · B | 가까운 퀘스트 NPC · 창고지기에게 걸어가기 |
| Enter · Esc | 채팅 · 창 닫기(없으면 타깃 풀기) |

- 겉모습은 `EntityInfos` (이름 · 몬스터 종류 · 레벨 · 무기 · 갑옷) 로 고른다 — 가죽 갑옷을 입으면 기사, 무기를 끼면 손에 든다. 다른 플레이어에게도 보인다.
- 초원과 숲은 한 풍경으로 그린다 (`WanderMaps.LandOf`) — 넘어가도 모습 · 카메라 · 가던 길은 그대로고 빛과 안개만 3초에 걸쳐 바뀐다.
- 장애물 · 출구 · 대륙의 자리는 서버가 보내지 않아 `WanderMaps.cs` 에 함께 갖는다. 서버 `world.content.json` 의 `Zones` · `Continents` 를 바꾸면 같이 바꾼다 (`Neo.Wander.Tests` 의 `WanderMapTests` 가 다르면 실패한다). 판정은 언제나 서버가 한다.
- 길찾기(`WanderPath`)는 서버와 같은 1m 격자의 A*. WASD 로는 벽에 부딪혀 되돌려질 수 있다. 숲의 동굴 입구 바위는 장식이라 서버에서는 막혀 있지 않다.
- 땅은 평평하고(서버 위치가 x · z 뿐) 전투는 타깃 방식이다 — 바닥을 겨누는 스킬 · 구르기는 없다.
- 퀘스트/거래 · 길드/창고 · 우편/경매 창의 내용은 2D 클라이언트의 패널을 그대로 쓴다 (`NeoWander3D.csproj` 의 링크).
- 모델은 모두 CC0 — [godot3d/assets/README.md](godot3d/assets/README.md).

검증: `godot --headless --path samples/World/godot3d -- --scenario --server=http://localhost:5090` (`--websocket`). 로비 → 입장 → 클릭 이동 · 장애물 돌아가기 · NPC 창 · 클릭 사냥 · 퀘스트 반납 · 장비 겉모습 · 숲으로 걸어 넘기(화면이 이어짐) · 파티 던전, 31항목 (장비가 떨어지지 않으면 29). 헤드리스가 아니면 `--shots=폴더` 로 화면을 저장한다.
확인한 환경: Godot 4.7.2 .NET (Linux, 헤드리스 · 소프트웨어 Vulkan 화면). 실제 GPU 의 프레임 수는 재지 않았다.

### 헤드리스 검증 시나리오 (2D 클라이언트)

```powershell
godot --headless --path samples/World/godot -- --scenario --server=http://localhost:5090            # TCP
godot --headless --path samples/World/godot -- --scenario --websocket --server=http://localhost:5090 # WebSocket
```

새 게스트 둘로 아래 항목(94개 — 나무 검이 떨어지지 않으면 93개)을 확인하고 `[PASS]`/`[FAIL]` 을 찍은 뒤 종료 코드(0 = 모두 통과)로 끝난다:
게스트 로그인 · 캐릭터 만들기 · 이름 중복 · 짧은 이름 거절 · 목록 · 입장(티켓 → 존 서버) · 맵 · 엔터티 번호 · 서로 보기 · NPC · 골드 ·
걷기(예측 · 확인) · 다른 플레이어의 이동 수신 · 보간 위치 · 보정 없음 · 왕복 시간 · 골드 줍기 · 원장 반영 · 경계 너머의 숲이 보임 · 걸어서 숲으로(존 이동 없이) · 위치와 엔터티 번호가 이어짐 ·
떠난 플레이어가 사라짐 · 주변 채팅(필터가 가림) · 숲의 플레이어에게 귓속말 ·
사냥(내 HP · 레벨 · 몬스터 보임 · 타깃 HP · 다가가 스킬로 처치 · 경험치 · 골드와 젤리 보상 · 가방에 젤리 · 젤리는 낄 수 없음 · 나무 검을 끼면 공격력 +15) ·
퀘스트(정의 · NPC 받음 · 장로 대화에 받을 수 있는 퀘스트 · 슬라임 퇴치 · 젤리 모으기 받기 · 모으기 = 가방의 젤리 · 처치하면 진행 · 버리기) ·
거래(B 가 신청 받음 · 수락하면 둘 다 창 · 상대 제안이 보임 · 둘 다 잠금 · 확정 → 완료 · B 가방에 젤리) ·
길드 · 창고(창고지기 목록 · 사냥해 골드 모으기 → 길드 만들기 · 초대 받음 · 수락 · 접속 ● · 길드 채팅 · 금고 알림 · 창고 열기 · 골드 넣기 · 꺼내기, 숲으로 가도 길드 그대로 · 숲까지 길드 채팅, 금고 비우기 · 넘기기 · 떠나기 · 해산) ·
우편 · 경매(우편함 · 경매인 목록 · 골드를 붙여 보내기 · 새 우편 알림 · 목록 · 첨부 받기 · 젤리 올리기 · 이름으로 찾기 · 즉시 구매 · 물건 우편 · 받기 · 대금 우편 · 받기) ·
파티(초대 받음 · 거절 알림 · 초대 · 수락 · 파티 채팅이 숲으로 · 초원 파티원의 위치/HP · 파티장이 동굴 던전으로 · 파티원이 던전에 있는 것을 앎 · 떠나면 해산 · 동굴 출구로 입구 앞) · 같은 기기 자격 = 같은 계정 · 다른 기기 재입장 · 앞 연결 kick · kick 은 재접속 안 함 · 콜백이 메인 스레드에서.

**확인한 환경**: Godot 4.7.2 .NET (Windows, 헤드리스) — 서버 한 대 TCP 30/30, 서버 두 대(`SplitMaps`) TCP 30/30 · WebSocket 30/30.
사냥을 더한 뒤 (M6): 서버 두 대에서 TCP 41/41 · WebSocket 41/41 (두 번 모두 나무 검은 떨어지지 않아 41개).
파티 · 던전을 더한 뒤 (M7): 서버 두 대(`SplitMaps`)에서 TCP 52/52 · 51/51, WebSocket 51/51 · 51/51 (51개는 나무 검이 떨어지지 않은 경우).
거래 · 퀘스트를 더한 뒤 (M8): 서버 두 대(`SplitMaps`)에서 TCP 63/63 · WebSocket 63/63.
길드 · 계정 창고를 더한 뒤 (M9): 서버 두 대(`SplitMaps`)에서 TCP 80/80 · WebSocket 79/79 (79개는 나무 검이 떨어지지 않은 경우).
우편 · 경매장을 더한 뒤 (M10): 서버 두 대(`SplitMaps`)에서 TCP 91/91 · WebSocket 91/91 (91개는 나무 검이 떨어지지 않은 경우). 두 클라이언트 시나리오를 같은 서버에서 동시에 돌리면 서로의 슬라임을 잡아 처치 단계가 실패할 수 있다 — 하나씩 돌린다.
심리스 경계를 더한 뒤: 서버 두 대에서 TCP 93/93, 서버 한 대에서 WebSocket 93/93 (나무 검은 떨어지지 않았다). 3D 는 서버 두 대에서 31/31.
채팅을 더한 뒤 (32항목): 서버 두 대에서 TCP 4번 · WebSocket 12번 돌렸다. 9번은 32/32 였고, 7번은 실패했다.
- 실패 내역: WebSocket 존 이동 5번, 다른 기기 재입장 1번, 떠난 플레이어가 사라짐 1번.
- 존 이동 실패는 서버 로그로 보면, 클라이언트가 두 번째 서버에 붙은 뒤 입장 응답 없이 끊고 게이트웨이로 다시 들어오려다 실패한 경우다.
- 채팅 항목은 존 이동이 된 경우 모두 통과했다.
- 채팅 전 코드에서도 6번 중 1번 같은 종류로 실패했다 (설계 문서 §10 "M5 마무리").
- 원인은 서버의 WebSocket 닫기(마지막 `Transfer` · `Kicked` 유실)였고 고쳤다 — 고친 뒤 서버 두 대에서 WebSocket 4번 · TCP 2번 모두 통과 (설계 문서 §10 "Unity WebGL 월드 전송").

## 봇 · 부하 측정

```powershell
# 서버 (Release, 로그 줄이기, 게스트 가입 요청 제한 풀기 — 봇은 한 IP 에서 수천 번 가입한다)
dotnet build samples/World/Neo.Wander.Server -c Release
${env:Neo__Web__RateLimit__Policies__app-login__PermitLimit}="100000"; $env:Logging__LogLevel__Default="Warning"
dotnet samples/World/Neo.Wander.Server/bin/Release/net10.0/Neo.Wander.Server.dll --urls http://localhost:5090

# 봇 1,000개 — 100초에 걸쳐 들여보내고 120초 측정 (--exit-chance 로 출구 · 존 이동, --websocket)
dotnet run -c Release --project tools/Neo.World.Bots -- --bots 1000 --duration 120 --ramp 100 --exit-chance 0 --out result.json
```

봇은 게스트 가입 → 캐릭터 → 입장 → 20Hz 로 걷기(보이는 골드 쪽 · 아무 곳 · 가끔 출구)를 하고 (`--hunt 0.5` 면 절반은 가까운 몬스터를 타깃해 다가가 쿨다운마다 스킬 · 쓰러지면 부활, `--party 0.4 --party-size 4` 면 40%가 4명 파티 — 파티장이 이름으로 초대 · 나머지 수락 · 가끔 파티 채팅 · 숲의 동굴 던전으로), 끝에 클라이언트 수치(입장 수 · 이동 · 보정 · 골드 · 존 이동 · 재접속 · RTT · 바이트 · 오류)와
서버 수치(`GET api/wander/stats?seconds=N` — 틱 p50 · p95 · p99 · 최대 · 밀린 틱 · CPU · 메모리 · 송신량)를 찍는다. 측정 결과는 docs/MMORPG_SERVER_DESIGN.md §10 M5.

> **Windows 노트북에서 잴 때**: 백그라운드로 띄운 프로세스는 저전력 코어에만 놓일 수 있다. 샘플 서버와 봇은 시작할 때 이것을 끈다(`samples/Shared/ProcessSpeed.cs`).
> 끝에 찍는 RTT 는 측정 구간 전체가 아니라 연결마다 끝 무렵 10초쯤의 이동 평균이다.

> **파일 SQLite 는 한 대 · 개발용이다.** 봇 1,000개가 한꺼번에 나가면(퇴장 저장 1,000건 · 골드 반영) SQLite 한 파일이 쓰기를 차례로 받느라 몇 분 걸리고,
> 그 사이 바로 다시 1,000개가 들어오면 가입 · 캐릭터 읽기가 밀려 입장 시간 초과가 난다. 많은 접속 · 대량 재접속은 서버 DB(PostgreSQL · SQL Server · MySQL · MariaDB —
> ARCHITECTURE §3)를 쓴다. 샘플은 WAL 모드로 연다 (읽기가 쓰기를 기다리지 않게).

### 프로세스 나누기 (Redis 백플레인 · 서버 DB)

게이트웨이와 존 서버를 따로 띄운다. 모두 같은 Redis 와 같은 서버 DB 를 쓰고, 게이트웨이를 먼저 띄운다 (DB 를 만든다).

> 샘플 DB 는 `EnsureCreated` 로 만든다 — **이미 있는 DB 에는 새 테이블을 더하지 않는다.** M9 의 길드 테이블(`NeoWorldGuilds` · `NeoWorldGuildMembers`)이 없는 옛 DB(파일 SQLite `wander.db` · SQL Server `NeoWander`)라면 파일을 지우거나 새 DB 이름으로 띄운다 (M9 측정은 `Database=NeoWanderM9`). M10 의 `NeoWorldMails` · `NeoWorldAuctions` 도 마찬가지 (측정은 `Database=NeoWanderM10`). 운영 서비스는 마이그레이션으로 (Heroes `AddWorldGuilds` · `AddWorldMailAndAuctions`).

```powershell
$common = @('--Neo:Redis:ConnectionString=localhost:6379', '--Wander:DatabaseProvider=SqlServer',
  '--ConnectionStrings:Wander=Server=localhost;Database=NeoWander;Integrated Security=True;TrustServerCertificate=True')
# 실행 폴더에서 (appsettings.json 은 지금 폴더에서 읽는다 — 저장소 루트에서 dll 을 바로 띄우면 게스트 로그인 · 맵 설정이 빠진다)
Set-Location samples/World/Neo.Wander.Server/bin/Release/net10.0
dotnet Neo.Wander.Server.dll @common --Wander:Role=Gateway --urls http://localhost:5090
dotnet Neo.Wander.Server.dll @common --Wander:Role=Zone --Wander:Maps:0=1 --urls http://localhost:5091 --Neo:World:TcpPort=7777 --Neo:World:Entry:ServerId=zone-1 --Neo:World:Entry:PublicWebSocketUrl=ws://localhost:5091/world
dotnet Neo.Wander.Server.dll @common --Wander:Role=Zone --Wander:Maps:0=2 --Wander:Maps:1=3 --urls http://localhost:5092 --Neo:World:TcpPort=7778 --Neo:World:Entry:ServerId=zone-2 --Neo:World:Entry:PublicWebSocketUrl=ws://localhost:5092/world
```

봇은 게이트웨이로 붙고, 서버 수치는 프로세스마다 읽는다 (`--stats` 여러 번). 재접속 물결(`--drop-at`)은 들여보낸 뒤 그 시각에 봇 일부의 연결을 갑자기 끊는다.

```powershell
${env:Neo__Web__RateLimit__Policies__app-login__PermitLimit} = '100000'   # 게이트웨이를 띄우기 전에 (봇 게스트 로그인)
dotnet tools/Neo.World.Bots/bin/Release/net10.0/neo-world-bots.dll --server http://localhost:5090 --bots 1000 --ramp 60 --duration 120 --exit-chance 1 --drop-at 60 --drop-fraction 0.3 --stats http://localhost:5090 --stats http://localhost:5091 --stats http://localhost:5092
```

요청 제한도 Redis 로 나누려면 `--Neo:Web:RateLimit:Store=Redis`. 다른 데이터와 섞지 않으려면 Redis DB 번호를 따로 (`localhost:6379,defaultDatabase=15`).
거래 · 퀘스트를 더하려면 `--trade 0.2 --quest 0.3` (짝 100 · 퀘스트 300명 — 둘 다 초원에 머문다). 서버 수치에 거래 반영 시간 · 닫힌 사유 · 퀘스트 완료가 함께 나온다.
길드 · 창고를 더하려면 `--guild 0.3 --guild-size 10 --storage 0.2` (길드 30개 × 10명 — 길드장이 사냥해 5 골드를 모아 만들고 초대, 길드원은 돌아다니며 채팅 · 금고; 창고 200명 — 초원의 창고지기에게 넣기 · 꺼내기). 서버 수치에 길드 쓰기 · 금고 · 창고 반영 시간이 함께 나온다.
우편 · 경매를 더하려면 `--mail 0.3 --auction 0.3` (우편 짝 150 · 경매 300명 — 모두 초원의 우편함 옆). 사냥으로 얻은 젤리를 보내고 올리므로 `--Neo:World:Zones:0:Monsters:0:Count=100` 으로 슬라임을 늘리면 더 많이 쓴다.
1,000명 · 2,000명 측정 결과는 설계 문서 §10 "프로세스를 나눈 Redis 부하 측정", 사냥을 더한 1,000명은 §10 "M6", 파티 100개를 더한 1,000명은 §10 "M7", 거래 · 퀘스트를 더한 1,000명은 §10 "M8", 길드 · 창고를 더한 1,000명은 §10 "M9", 우편 · 경매를 더한 1,000명은 §10 "M10".

## 코드 둘러보기

- 서버 `Neo.Wander.Server/WanderServer.cs` — 게이트웨이(`AddNeoIdentity` · `AddNeoWorldGateway` · 캐릭터 API)와 존 서버(`AddNeoWorld().AddPersistence()`)를 한 프로세스에,
  맵 · NPC · 골드 · 출구와 몬스터 · 퀘스트 · 길드 규칙은 `world.content.json`, 포트 · DB 같은 운영 값은 `appsettings.json`. `Neo:Redis:ConnectionString` 을 주면 Redis 백플레인(서버를 프로세스 · 기계로 나눌 때).
- 서버 `WanderStats.cs` — 월드 미터(`Neo.World`)를 프로세스 안에서 들어 틱 백분위를 낸다 (운영은 OpenTelemetry).
- 클라이언트 `godot/WanderSession.cs` — SDK 를 감싼 게임 동작 (`SignInAsync` · `CreateAsync` · `EnterAsync` · `StepToward` · `WalletGoldAsync` · `NearestMonster` · `HuntStep`).
  `godot/Main.cs` — 화면: 입력 → 20Hz `Move`, 다른 엔터티는 `TryGetRenderPosition`(보간), 내 캐릭터는 `Movement`(예측).

## 값과 글

- 몬스터, 아이템, 퀘스트, 가격: `Neo.Wander.Server/world.content.json`. 바꾼 뒤 서버를 다시 켠다.
- 글: 2D 와 3D 화면이 `godot/localization/wander.ko.json` 하나를 함께 쓴다. 아이템 · 몬스터 이름을 바꾸면 `world.content.json` 의 이름도 같이 바꾼다.
