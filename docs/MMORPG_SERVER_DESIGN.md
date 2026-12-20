# MMORPG 서버 설계

> 상태: **설계 확정 (2026-12-16) — 전투 방식 ①로 결정, 나머지는 추천안으로 진행. 구현은 M1부터.** (§11 결정 열 참고)
> 진행: **M1 전송 · 프로토콜 구현** (§10) — 사용법은 ARCHITECTURE §5.7.
> 기준: master `9ed25be` (.NET 10, ASP.NET Core, SignalR `Neo.Realtime`, Redis 프레즌스 · 요청 제한, `Neo.Economy` 원장 · 아웃박스, C# · TS 게임 SDK).

이 문서는 Neo.net 위에 MMORPG 서버를 올릴 때 **무엇이 이미 있고, 무엇을 새로 만들고, 기존 인증 · SDK · 원장과 어떻게 잇는지**를 정한다.

---

## 1. 요약

- **IOCP**: Neo.net 에는 IOCP 를 직접 다루는 코드가 없다. 하지만 Kestrel 과 `System.Net.Sockets` 의 비동기 소켓이 Windows 에서는 IOCP, Linux 에서는 epoll 위에서 돈다. 그래서 MMORPG 서버도 IOCP 를 직접 짜지 않고 **Kestrel 의 연결 처리기(`ConnectionHandler`) + `System.IO.Pipelines`** 로 원시 TCP · WebSocket 을 받는다. C++ IOCP 서버가 직접 하던 일(Overlapped I/O, 완료 포트 스레드, 버퍼 풀)을 런타임이 대신한다.
- **부족한 것**: 지금 실시간 계층(SignalR 허브)은 로비 · 채팅 · 턴제용이다. MMORPG 에 필요한 **고정 틱 월드 시뮬레이션, 존 · 채널 분할, 시야(AOI) 기반 전송, 바이너리 패킷 프로토콜, 게임 전용 소켓 서버**가 없다.
- **방향**: 기존 ASP.NET Core 서비스는 **로그인 · 로비 · 상점 · 원장 · 채팅을 맡는 "게이트웨이"** 로 그대로 쓰고, 월드는 **새 존 서버(`Neo.World`)** 가 맡는다. 둘은 **일회용 입장 티켓**(Redis)과 **원장 API** 로만 연결한다.

## 2. 지금 있는 것 (저장소에서 확인)

| 영역 | 현재 | MMORPG 에서 |
|---|---|---|
| 소켓 I/O | Kestrel(HTTP · WebSocket) · SignalR. OS 수준은 IOCP / epoll | 그대로 활용 — 존 서버도 Kestrel 의 연결 처리기로 받는다 |
| `Neo.Network.Tcp` | 길이 접두 4바이트 프레이밍, `TcpMessageServer` · `TcpSession` (메시지마다 `byte[]` 할당, 쓰기마다 `Flush`, 세마포어) | 사내 연동 · 도구용으로 남긴다. 존 서버에는 할당 · 시스템 호출이 많아 쓰지 않는다 |
| 실시간 (`Neo.Realtime`) | SignalR 허브, JSON/MessagePack, Redis 백플레인, 프레즌스(임대 · 접속자 수/목록), `KickPrevious`, 제재 kick | 로비 · 길드 · 귓속말 · 친구 알림 · 월드 밖 UI 에 그대로 쓴다. 이동 · 전투 패킷은 싣지 않는다 (§4.1) |
| 인증 (`Neo.Identity`) | JWT(HMAC-SHA256 대칭키 `Neo:Jwt:SigningKey`) · 리프레시 · 게스트 · Apple/Google · 제재 | 로그인은 그대로. 존 서버는 JWT 를 직접 검증하지 않고 입장 티켓을 쓴다 (§6) |
| 원장 (`Neo.Economy`) | 지급 · 차감 원자 처리, `ReferenceId` 멱등, 잔액 0 이상 CHECK, 아웃박스 | 재화 · 거래 · 캐시 아이템의 정본. 존 서버가 원장 API 를 부른다 (§7) |
| 보호 (§5.5) | 멱등 키, 요청 제한(Redis 공유), 최소 클라이언트 버전, 제재 | 게이트웨이 API 에 그대로. 존 서버는 별도의 패킷 속도 제한을 둔다 (§8) |
| SDK | C# `Neo.Client`(+Realtime, netstandard2.1, Unity · Godot), TS `@neo/game-client`(Cocos) | 로그인 · 로비는 그대로. 월드 접속용 `Neo.Client.World` / `@neo/world-client` 를 새로 만든다 (§9) |
| CodeGen | `Neo.CodeGen` — 엔터티 → C# 서버 · C# 클라이언트 · TS 클라이언트 | 패킷 스키마 → C# · TS 직렬화 코드 생성으로 넓힌다 (§5) |
| 관측성 | `Neo.Observability` (OpenTelemetry) | 틱 시간 · 존별 인원 · 송수신 바이트 지표를 더한다 |

## 3. 전체 구조

```
                 ┌──────────────────────────── 게이트웨이 (기존 ASP.NET Core 서비스) ───────────────────────────┐
 클라이언트 ──HTTPS──▶ 로그인 · 캐릭터 선택 · 상점 · 우편 · 원장 API      SignalR 허브: 채팅 · 길드 · 친구 · 프레즌스 │
   │             └──────────┬───────────────────────────────────────────────┬──────────────────────────────┘
   │                        │ ① 입장 요청 → 존 배치 조회 · 티켓 발급            │ 원장 (Neo.Economy, DB)
   │                        ▼                                               ▲
   │                 ┌──────────────┐  존 · 채널 배치, 서버 상태, 티켓      │ ④ 재화 · 아이템 변동 (멱등 ReferenceId)
   │                 │    Redis     │◀────────────────────────┐             │
   │                 └──────────────┘                         │             │
   │ ② TCP(또는 WebSocket) + 티켓          ┌──────────────────┴─────────────┴──┐
   └──────────────────────────────────────▶│   존 서버 (Neo.World, 새 프로세스)  │ ③ 캐릭터 상태 저장 (write-behind, DB)
                                           │  존 A ch1 · 존 A ch2 · 던전 #381 … │
                                           └────────────────────────────────────┘
```

| 구성 | 역할 | 상태 |
|---|---|---|
| **게이트웨이** | 로그인(기존 Identity), 캐릭터 목록 · 생성, 월드 입장 티켓 발급, 상점 · 우편 · 원장 조회, 채팅 · 길드 · 친구(SignalR) | 기존 서비스 + 엔드포인트 추가 |
| **월드 디렉터리** | 어떤 존 · 채널이 어느 존 서버에 있는지, 서버 부하, 채널 정원. Redis 해시 + 임대(프레즌스 임대와 같은 방식) | 새 라이브러리 (`Neo.World.Directory`) |
| **존 서버** | 존 · 채널 · 인스턴스 던전을 여러 개 띄워 고정 틱으로 시뮬레이션. 클라이언트 연결을 직접 받는다 | 새 호스트 (`Neo.World`) |
| **DB** | 계정 · 캐릭터 · 인벤토리 · 원장. 기존 4개 DB 공급자 그대로 | 엔터티 추가 |
| **Redis** | 티켓 · 디렉터리 · 세션 잠금 · 서버 간 메시지 | 기존 `AddNeoRedis` |

게이트웨이와 존 서버는 같은 솔루션 · 같은 DB 를 쓰되 **프로세스를 나눈다**. 존 서버는 GC 일시 정지와 CPU 를 틱에 몰아줘야 해서, HTTP API 부하와 섞지 않는다 (작은 규모에서는 한 프로세스에 함께 띄울 수 있게 `AddNeoWorld()` 를 같은 호스트에 붙이는 것도 허용한다).

## 4. 전송 계층

### 4.1 왜 SignalR 이 아닌가

SignalR 은 메서드 이름 + 인자 단위의 RPC 이고, 연결마다 허브 디스패치 · 직렬화 · 그룹 브로드캐스트가 붙는다. 수백 명이 보이는 필드에서 초당 10~20번 상태를 보내려면 **패킷을 직접 묶고(배치), 받는 사람마다 다른 내용(AOI)을 보내고, 할당 없이 쓰는** 경로가 필요하다. 그래서 월드 트래픽은 별도 소켓 서버로 받는다. 로비 · 채팅 · 알림은 SignalR 에 남긴다 (오히려 그게 맞다).

### 4.2 존 서버 소켓 (IOCP / epoll 위)

```csharp
builder.WebHost.ConfigureKestrel(k =>
{
    k.ListenAnyIP(7700, o => o.UseConnectionHandler<WorldConnectionHandler>());   // 원시 TCP (PC · 모바일 네이티브)
    k.ListenAnyIP(7701);                                                          // HTTPS + WebSocket /world (WebGL · Cocos 웹)
});
```

- `WorldConnectionHandler` 는 `ConnectionContext.Transport`(PipeReader/PipeWriter)로 읽고 쓴다. Kestrel 소켓 전송이 Windows 에서 IOCP, Linux 에서 epoll 을 쓰고, 버퍼는 메모리 풀에서 빌린다 → **메시지마다 할당이 없다.**
- WebSocket 연결도 같은 `IWorldSession` 으로 감싸 이후 처리는 똑같다 (브라우저는 원시 TCP · UDP 를 열 수 없다 — Unity WebGL · Cocos 웹은 WebSocket 만 가능).
- TLS: 원시 TCP 는 기본 평문 + 패킷 무결성은 세션 키 HMAC (선택), 필요하면 Kestrel `UseHttps` 를 원시 TCP 에도 붙일 수 있다. 결정 §11-D.
- 보내기: 존 틱이 끝날 때 세션마다 **한 번** 모아서 `PipeWriter.FlushAsync` (Nagle 끔). 느린 클라이언트는 쓰기 대기량 상한(예: 256KB)을 넘으면 끊는다.

### 4.3 UDP (선택, 2단계)

논타깃 액션처럼 이동 · 타격 판정이 50ms 단위로 중요하면 TCP 의 재전송 지연(head-of-line blocking)이 체감된다. 이때는 **이동 · 상태 스냅샷만 UDP(비신뢰 + 순서)**, 나머지는 TCP 로 둔다. UDP 소켓도 .NET `Socket.ReceiveFromAsync` 가 IOCP / epoll 위에서 돈다. 신뢰 UDP 계층은 직접 만들지 않고 검증된 라이브러리(LiteNetLib 등) 채택을 먼저 검토한다. **처음에는 TCP 만으로 시작**한다.

> **결정 (§11-A ①, 2026-12-16)**: 전투 방식을 탭 타깃 / 가벼운 논타깃으로 정했으므로 UDP 는 **M6 전까지 범위 밖**이다. M1~M5 는 TCP(+ 웹용 WebSocket) 20Hz 로만 만든다.

## 5. 패킷 프로토콜

### 5.1 프레임

```
[u16 길이][u16 메시지 ID][본문 …]         길이 = 메시지 ID + 본문, 최대 64KB (큰 데이터는 게이트웨이 HTTP 로)
```

- **바이트 순서: 리틀 엔디언** (M1 에서 확정). 서버 · 클라이언트 CPU(x64 · ARM)가 모두 리틀 엔디언이라 변환이 없고, JS 는 `DataView` 에 `littleEndian = true` 로 읽는다.
- 받는 쪽 길이 상한은 설정(`Neo:World:MaxInboundFrameLength`, 기본 4KB)으로 더 낮춘다 — 클라이언트 → 서버 메시지는 작다. 넘으면 본문이 오기 전에 끊는다.

- 한 TCP 쓰기에 여러 프레임을 붙여 보낸다 (틱 배치).
- 시퀀스 · ack 는 TCP 에서는 필요 없고, UDP 를 붙일 때 그 채널에만 둔다.
- 압축: 큰 스냅샷(입장 시 주변 전체)만 선택적으로 (LZ4). 일반 델타는 압축하지 않는다.

### 5.2 직렬화와 코드 생성

C# 서버 · C# 클라이언트(Unity IL2CPP · Godot) · TS 클라이언트(Cocos)가 **같은 스키마**에서 나온 코드를 써야 한다.

| 안 | 장점 | 단점 |
|---|---|---|
| **A. 자체 스키마 + `Neo.CodeGen` 확장 (추천)** | 기존 CodeGen 흐름(C# · C# 클라이언트 · TS 를 한 정의에서) 그대로. `Span<byte>` 기반 읽기/쓰기로 할당 없음. IL2CPP 리플렉션 문제 없음. 비트 단위 양자화(위치 16비트 등) 같은 게임 전용 최적화를 넣기 쉽다 | 만들고 유지할 코드가 생긴다 (스키마 · 생성기 · 테스트) |
| B. Protocol Buffers | 성숙, 다언어, 스키마 진화 규칙 | C# 생성 코드가 할당이 많고(메시지 객체) Unity 에서 무겁다. 양자화는 직접 |
| C. MessagePack / MemoryPack | 빠름, 이미 SignalR 에 MessagePack 있음 | TS · IL2CPP 지원이 고르지 않거나 별도 설정 필요, 스키마 공유가 코드 기반 |

스키마 예 (설계 때 YAML 로 적었으나 **구현은 JSON** `model/world/protocol.json` — 저장소에 YAML 파서 의존을 늘리지 않으려고. 필드 순서 = 바이트 순서):

```yaml
messages:
  MoveInput:          { id: 0x0101, dir: c2s, fields: { seq: u16, x: q16, z: q16, yaw: u8, flags: u8 } }
  EntitySnapshot:     { id: 0x0201, dir: s2c, fields: { tick: u32, entities: "list<EntityState>" } }
  EntityState:        { struct: true, fields: { id: varint, x: q16, z: q16, yaw: u8, hpPct: u8, anim: u8 } }
```

(실제 파일에서는 `"MoveInput": { "id": "0x0101", "dir": "c2s", "fields": { "seq": "u16", "x": "q16", … } }` 처럼 적는다. 생성: `dotnet run --project tools/Neo.CodeGen -- protocol model/world/protocol.json`, CI 는 커밋본과 같은지 확인한다.)

`q16` = 존 크기 기준으로 양자화한 16비트 좌표 (프로토콜에는 `ushort` 로 실리고, 변환은 `Q16.Encode/Decode` · `q16.encode/decode`). `varint` = 부호 없는 LEB128(u32), `string` = varint 바이트 수 + UTF-8, `list<T>` = varint 개수 + 항목. 구조체 안에는 list 를 두지 않는다 (값 타입으로 재사용하려고). 스키마 해시(FNV-1a)는 생성 코드에 상수로 들어가 `Enter.schemaHash` 로 호환을 확인한다. 생성 결과: `Neo.World.Protocol`(C#, netstandard2.1 + net10.0 — 서버와 SDK 공용), `@neo/world-protocol`(TS).

## 6. 인증 · 입장 (기존 Identity 와 연결)

```
1. 클라이언트 → 게이트웨이  POST api/world/enter { characterId }        (기존 JWT, 기존 제재 · 최소 버전 · 요청 제한 적용)
2. 게이트웨이: 캐릭터 소유 확인 → 디렉터리에서 존 · 채널 · 존 서버 선택 → 티켓 발급
      Redis SET world:ticket:{랜덤 32바이트} = { userId, characterId, zone, channel, serverId, issuedAt }  EX 30
      → { host, port, wsUrl, ticket }
3. 클라이언트 → 존 서버  연결 후 첫 패킷 Enter { ticket, clientVersion }
4. 존 서버: Redis GETDEL 로 티켓을 한 번만 소비 · serverId 가 자기인지 확인 → 세션 시작
```

- **JWT 를 존 서버로 보내지 않는 이유**: 지금 JWT 는 HMAC 대칭키라 존 서버가 검증하려면 서명 키(=토큰을 만들 수 있는 키)를 모든 존 서버에 둬야 한다. 티켓은 30초 · 일회용 · 특정 서버 전용이라 새어도 피해가 작다. 존 서버에는 JWT 키가 필요 없다.
- **중복 접속**: 캐릭터 단위가 아닌 **계정 단위 월드 세션 잠금** `world:session:{userId}` (Redis, 임대 갱신). 새 입장이 오면 이전 존 서버에 kick 메시지(Redis 채널)를 보내고 저장이 끝날 때까지 기다린 뒤 입장시킨다 — 아이템 복사 방지의 핵심. 기존 `KickPrevious` 와 같은 사유 코드(`duplicate`)를 쓴다.
- **제재**: 제재가 적용되면 기존 `IRealtimeConnectionManager.DisconnectUserAsync` 가 불린다. 존 서버용 구현을 추가해 Redis 채널로 모든 존 서버에 전달 → 해당 세션을 `sanctioned` 로 끊는다. 존 서버가 매 패킷 DB 를 보지 않는다.
- **최소 버전**: 게이트웨이(426)에서 이미 막는다. Enter 의 `clientVersion` 은 프로토콜 호환만 본다 (스키마 해시 비교).
- **재접속**: 연결이 끊기면 캐릭터를 즉시 지우지 않고 유예(예: 20초) 동안 월드에 남긴다. 그 안에 게이트웨이에서 재입장 티켓을 받으면 같은 존 서버로 붙는다.

## 7. 저장 · 원장 (기존 Economy 와 연결)

데이터를 세 종류로 나눈다.

| 종류 | 예 | 정본 | 저장 시점 |
|---|---|---|---|
| **휘발 상태** | 위치, HP · MP, 버프, 어그로 | 존 서버 메모리 | 저장 안 함 (위치 · HP 는 로그아웃 · 존 이동 · 주기 저장 때만) |
| **캐릭터 진행** | 레벨 · 경험치, 퀘스트, 스킬, 장비 착용, 일반 인벤토리 | 존 서버 메모리 → DB | **write-behind**: 바뀐 캐릭터만 30~60초마다 · 로그아웃 · 존 이동 때 한 번에. 행 버전(`If-Match` 와 같은 낙관적 동시성)으로 덮어쓰기 방지 |
| **가치 있는 자산** | 골드 · 유료 재화, 거래 · 경매 · 우편 · 강화 결과, 캐시 아이템 | **`Neo.Economy` 원장** | **즉시, 원자적**. `ReferenceId` = `{serverId}:{tick}:{이벤트}` 로 멱등 — 존 서버가 재시도해도 한 번만 반영 |

- 몬스터 골드 드롭처럼 잦은 변화는 틱마다 원장을 부르지 않고 **캐릭터별로 모아 10초마다 한 번** 원장 연산(`Changes` 여러 개)으로 반영한다. 서버가 죽으면 마지막 10초분 드롭만 잃는다 (복사는 안 생긴다 — 원장 쪽이 정본).
- 플레이어 간 거래는 양쪽 차감 · 지급을 **한 원장 연산**으로 묶는다 (원장이 이미 여러 `Changes` 를 원자적으로 처리).
- 원장 이벤트는 기존 아웃박스로 나가 로그 · 분석 · 우편 알림에 쓰인다.
- 장비 강화처럼 일반 아이템과 원장 아이템의 경계는 §11-E 에서 정한다 (추천: 거래 가능 아이템은 모두 원장, 귀속 아이템 · 소모품은 캐릭터 진행).

## 8. 존 서버 내부

### 8.1 스레드 모델

```
I/O (Kestrel, IOCP/epoll 스레드)  ──파싱──▶  존별 입력 큐 (Channel<T>, 단일 소비자)
                                                   │
틱 워커 스레드 N개 (코어 수)  ── 각 워커가 존 여러 개를 맡아 고정 간격으로 ──▶  입력 처리 → 시뮬레이션 → AOI → 송신 버퍼
```

- **존 하나는 한 스레드에서만** 돈다 (액터 모델). 존 안의 게임 로직에는 잠금이 없다.
- I/O 스레드는 패킷을 파싱해 큐에 넣기만 한다. 게임 로직을 I/O 스레드에서 돌리지 않는다.
- 존끼리의 일(존 이동, 파티 · 길드 알림)은 메시지로만 주고받는다.
- 틱: 기본 **20Hz (50ms)**, 존마다 설정. 워커는 `PeriodicTimer` 가 아닌 고해상도 대기 + 지연 보정으로 일정하게 맞추고, 틱 초과는 지표로 남긴다.
- GC: 서버 GC + `GCSettings.LatencyMode = SustainedLowLatency`, 패킷 · 엔터티는 풀링. 틱 경로 할당 0 을 테스트로 확인한다 (`GC.GetAllocatedBytesForCurrentThread`).

### 8.2 엔터티와 시뮬레이션

- 엔터티는 ID + 컴포넌트 배열(위치, 이동, 전투, AI). 처음부터 ECS 프레임워크를 들이지 않고 단순 구조 + 시스템 함수로 시작한다.
- **서버 권위**: 클라이언트는 입력(이동 방향 · 스킬 사용)만 보낸다. 서버가 이동 속도 · 충돌 · 쿨다운을 검증한다. 클라이언트는 자기 캐릭터를 예측 이동하고, 서버 위치와 어긋나면 보정한다.
- 길찾기 · 충돌: 2D 그리드 / 내비메시(엔진에서 내보낸 데이터). 처음은 그리드.
- 패킷 속도 제한: 세션당 초당 메시지 수 · 바이트 상한 (토큰 버킷). 넘으면 버리고, 계속 넘으면 끊는다.

### 8.3 시야(AOI)

- **균일 그리드**: 셀 크기 = 시야 반경. 플레이어는 자기 셀 + 주변 8칸(3×3)의 엔터티를 본다.
- 틱마다 셀을 옮긴 엔터티만 이전 · 새 관찰자 집합을 비교해 `Appear` / `Disappear` 를 보낸다.
- 상태 전송은 **관찰자별 델타**: 지난번에 보낸 값과 다른 필드만. 거리에 따라 보내는 주기를 낮춘다 (가까우면 매 틱, 멀면 2~4틱마다).
- 세션당 틱 송신 예산(바이트)을 두고, 넘으면 우선순위(가까움 · 전투 중 · 파티원)로 자른다 — 사람이 몰리는 마을 · 공성에서도 대역폭이 일정하다.
- 채팅의 "주변" 범위도 같은 AOI 를 쓴다.

### 8.4 존 · 채널 · 인스턴스

- **존**: 맵 하나. **채널**: 같은 존의 복사본 (정원 초과 시 새 채널). **인스턴스**: 파티 · 던전 전용 일회성 존.
- 존 서버 한 대가 여러 존 · 채널 · 인스턴스를 띄운다. 디렉터리가 존 서버별 부하(인원 · 틱 여유)로 새 채널 · 인스턴스를 배치한다.
- **존 이동**: 출구 진입 → 현재 존이 캐릭터 상태를 저장(또는 메모리로 넘김) → 게이트웨이를 거치지 않고 디렉터리에서 다음 존 티켓 발급 → 같은 서버면 메모리 이동, 다른 서버면 클라이언트에 `Transfer{host, port, ticket}` → 재접속. 클라이언트는 로딩 화면.
- 심리스(경계 없는 대륙 + 경계 근처 엔터티 복제)는 복잡도가 매우 커서 **1차 범위에서 뺀다** (§11-B).

## 9. 클라이언트 SDK

| | C# (Unity · Godot) | TS (Cocos) |
|---|---|---|
| 새 패키지 | `Neo.Client.World` (netstandard2.1 + net10.0) | `@neo/world-client` |
| 전송 | TCP(`Socket`) · WebSocket(Unity WebGL 은 기존 jslib 브리지와 같은 방식) | WebSocket (웹) · 네이티브 빌드도 WebSocket |
| 입장 | `neo.World.EnterAsync(characterId)` — 기존 `NeoClient` 로 티켓을 받고 연결까지 | `neo.world.enter(characterId)` |
| 메시지 | 생성된 `Neo.World.Protocol` 타입, `world.On<EntitySnapshot>(…)` — 기존 Dispatcher 로 메인 스레드 | 생성된 TS 코드 |
| 존 이동 · 재접속 | SDK 가 `Transfer` · 끊김 유예를 처리하고 이벤트만 올린다 | 같음 |
| 보간 · 예측 | 위치 보간 버퍼 · 자기 캐릭터 예측 보정 도우미 (엔진 독립) | 같음 |

로그인 · 게스트 · 토큰 갱신 · 원장 조회 · 채팅 허브는 기존 `NeoClient` · `NeoRealtimeConnection` 을 그대로 쓴다.

## 10. 검증 · 단계 계획

| 단계 | 내용 | 완료 기준 |
|---|---|---|
| **M1 전송 · 프로토콜** ✅ 구현 | `Neo.World` 호스트, Kestrel 연결 처리기(TCP + WebSocket), 프레임, 스키마 → C# · TS 생성 | 에코 · 왕복 테스트, 틱 경로 할당 0, C# · TS 직렬화 결과가 바이트 단위로 같음 |
| **M2 존 시뮬레이션 · AOI** ✅ 구현 | 틱 워커, 존 액터, 이동 · 서버 권위 검증, 그리드 AOI, 델타 전송 | 결정적 틱 테스트(입력 → 상태), AOI 출입 테스트 |
| **M3 입장 · 디렉터리 · 존 이동** ✅ 구현 | 티켓, 월드 세션 잠금, 디렉터리 임대, 채널 생성, 존 이동, 재접속 유예, 제재 kick | TestHost + Redis 통합 테스트 (서버 두 대) |
| **M4 저장 · 원장** ✅ 구현 | 캐릭터 엔터티 · write-behind, 드롭 묶음 원장 반영, 거래 | 서버 강제 종료 후 복사 없음 · 손실 범위 테스트, 4개 DB |
| **M5 샘플 · 부하** ✅ 구현 | `samples/` 에 작은 MMO 샘플 (Godot 또는 Unity 클라이언트), 헤드리스 봇 도구(`tools/Neo.World.Bots`, C# SDK 사용) | 존 서버 1대에 봇 1,000명 · 20Hz 에서 틱 p99 < 25ms, 세션당 송신량 측정 |
| **M6 탭 타깃 전투** ✅ 구현 | 타깃 · 스킬(데이터) · 쿨다운 · 피해 · 죽음 · 부활, 몬스터 AI(어그로 · A* 추격 · 리시), 경험치 · 레벨, 드롭(원장) · 가방 · 장비, SDK(C# · TS), 샘플 사냥 | 서버 검증 · AI · 보상 테스트, 전투 틱 할당 0, 프로세스를 나눈 봇 1,000명(절반 사냥) |
| **M7 파티 · 파티 던전** ✅ 구현 | 파티(초대 · 수락 · 떠남 · 강퇴 · 위임 · 분배 규칙, 서버 간 — 저장소 + 백플레인), 파티 채팅, 파티원 위치/HP, 경험치 나누기 · 드롭 분배, AOI 파티원 우선, 파티 소유 인스턴스 던전(입장 규칙 · 비면 닫힘), SDK(C# · TS), 샘플 동굴 · Godot 파티 패널 | 서버 두 대 · Redis 통합 테스트, 봇 1,000 (파티 100개) 부하 |
| (선택) | UDP 이동 채널, 심리스 경계 | §11-A 에 따라 ②가 필요해지면 |

각 단계는 기존처럼 PR 하나씩, CI 를 통과시키며 진행한다.

**M1 에서 한 것** (2026-12-16)

- `src/Framework/World/Neo.World.Protocol` (netstandard2.1;net10.0, 의존성 없음): `WorldFrame`(쓰기 · `ReadOnlySequence`/`Span` 에서 꺼내기, 크기 초과 · 잘못된 길이 판정), `WorldWriter`/`WorldReader`(ref struct, 리틀 엔디언), `Q16`, 생성 메시지 `Generated/WorldMessages.g.cs`
- `src/Framework/World/Neo.World` (net10.0): `AddNeoWorld(configuration)` · `UseHandler<T>()` · `app.UseNeoWorld()`, `WorldConnectionHandler`(원시 TCP) · WebSocket `/world` → 공통 `IWorldSession`, ArrayPool 이중 송신 버퍼 · 배치마다 flush · Nagle 끔 · 송신 대기 상한, 토큰 버킷 속도 제한, `Ping` 자동 응답, 끊기 전 `Disconnect` 사유, TLS 옵션, 미터 `Neo.World`
- `tools/Neo.CodeGen`: `neo-codegen protocol <스키마.json> [--check]` — C# · TS 생성, 스키마 검사(ID 중복 · 타입 · 순환 · 예약 이름), 스키마 해시
- `clients/packages/neo-world-protocol` (`@neo/world-protocol`): 같은 프레임 · 읽기/쓰기 런타임 + 생성 코덱 + `FrameDecoder`
- 테스트: 실제 Kestrel 에 TCP · WebSocket · TLS 로 에코 · Ping 왕복, 1바이트씩 조각난 프레임 · 한 번에 붙은 프레임, 크기 초과 · 잘못된 프레임 · WebSocket 텍스트 → 끊기, 속도 제한 → 끊기, 송신 대기 상한, 서버 받기 → 처리 → 보내기 경로 할당 0, 인코딩 · 디코딩 할당 0, C# · TS 골든 바이트(`model/world/golden/*.bin`), CodeGen 스키마 검사 · 생성 결과 최신 여부
- 아직 없는 것 (다음 단계): 존 틱 · 입력 큐(M2), 입장 티켓 검증 · `Enter` 처리(M3 — 지금은 처리기로 넘긴다), C# 클라이언트 SDK `Neo.Client.World` · TS `@neo/world-client`(소켓 연결 · 재접속, M3 와 함께)

**M2 에서 한 것** (2026-12-16)

- `Neo.World.Zones`: `WorldZones`(호스티드 서비스 — 틱 워커 `Neo:World:Workers` 개, 존을 가장 덜 바쁜 워커에), `Zone`(액터: 입력 큐 → 이동 검증 → NPC → AOI 셀 → 관찰자별 송신 → 세션 flush), `EntityStore`(구조체 배열), `CollisionGrid`, `AoiGrid` · `AoiSystem`, `ZoneMessageHandler`(`Enter` · `MoveInput`), `AddZones()`
- 프로토콜: `ZoneInfo`(0x0012) · `MoveAck`(0x0102) · `AoiUpdate`(0x0202) · 구조체 `EntityDelta` 추가. 스키마에 **선택 필드**(`"optional": true`, 첫 선택 필드 앞에 존재 마스크 u8, 타입당 8개까지, 모르는 비트는 거절)를 더하고 C# · TS 생성기를 고쳤다
- 지표: `neo.world.tick.duration`(ms 히스토그램) · `neo.world.tick.overruns` · `neo.world.zone.sent` · `neo.world.zone.entities` · `neo.world.zone.players` (존 태그). `AddNeoObservability` 가 `Neo.*` 미터를 모두 내보내도록 바꿨다
- 테스트: 결정적 틱(같은 입력 → 같은 상태), 정상 이동 확인, 속도 핵 거절 · 서버 위치로 되돌림, 쌓인 예산 상한, 벽 통과 거절, 오래된 입력 번호 무시, AOI 셀 경계를 넘을 때 입장 · 퇴장(양쪽), 나간 플레이어 퇴장, 바뀐 필드만 담긴 델타 · 안 바뀌면 보내지 않음, 거리별 주기(가까움 매 틱 · 반경 밖 4틱), 예산 초과 시 가까운 순으로 보내고 나머지 다음 틱, 파티원 우선, 정상 상태 틱 할당 0(플레이어 20 + NPC 100), 우선순위 정렬, 개발용 티켓 파싱 · Production 차단, 실제 Kestrel 에 TCP 둘 + WebSocket 하나가 서로 보이고 움직임 · 퇴장을 받음, 입장 거절 코드, C# · TS 골든(`ZoneInfo` · `MoveAck` · `AoiUpdate` — 선택 필드 포함), CodeGen 선택 필드 생성 · 검사
- 부하 측정 (CI 기준 아님, `Category=Benchmark`): 존 하나 512m × 512m, NPC 400 + 플레이어 100(엔터티 500), Release, 개발 PC 한 스레드 — 틱 p50 **1.1–2.0ms**, p99 **2.4–4.1ms** (20Hz 예산 50ms), 틱당 송신 약 6.6KB(플레이어당 약 65B). 세 번 실행
- 설계와 다르게 / 더 정한 것:
  - `MoveInput` 은 이동 방향이 아니라 **클라이언트가 예측한 위치**를 보내고, 서버는 이동 예산(최대 속도 × 경과 시간 × 1.15, 쌓아도 0.5초분)으로 검증한다. 확인(`MoveAck`)은 틱마다 마지막 입력 하나에만
  - 보이는 집합은 매 틱이 아니라 **이웃 셀 구성원이 바뀐 틱에만** 다시 계산한다 (셀마다 바뀐 틱 기록). 그 사이에는 이미 보이는 엔터티의 바뀐 필드만 본다
  - 델타 필드를 줄이려고 스키마에 선택 필드(존재 마스크)를 새로 넣었다 (§5.2 에 없던 것)
  - 파티 우선순위: M7 에서 채웠다 — 존이 파티 연결(`PartyLink`)을 받아 송신 예산을 파티원부터 채운다
  - 입장은 개발용 티켓(`dev:맵:채널`)만 — 진짜 티켓 · 월드 세션 잠금 · 존 이동은 M3. 엔터티 ID 는 존 안에서만 유일 (존 이동 시 새로 받는다)
  - 시야 계산은 3×3 셀 안 전체를 보이는 것으로 친다 (원형 반경으로 자르지 않음) — 반경 밖은 낮은 주기로만 보낸다

**M3 에서 한 것** (2026-12-16)

- `Neo.World.Entry`: 디렉터리 · 티켓 · 세션 잠금 · 서버 간 메시지 계약(`IWorldDirectory` · `IWorldTicketStore` · `IWorldSessionStore` · `IWorldBus`)과 구현 두 가지 — 프로세스 메모리(`InMemoryWorldBackplane`), Redis(`RedisWorldBackplane`: 서버 임대 키 + 집합, 채널 해시 HSETNX, 티켓 GETDEL, 세션 잠금 해시 + Lua 비교 후 변경, pub/sub `bus:{서버}` · `bus:all`)
- 배치 `WorldPlacement`(채널 정원 → 가장 한가한 서버에 새 채널, 죽은 서버 채널 비우기, 인스턴스 번호), 티켓 발급 `WorldEntryService`(재접속 유예 중이면 같은 서버 · 존으로), 캐릭터 해석 `IWorldCharacterResolver`(기본: 캐릭터 ID = 사용자 ID)
- 게이트웨이 `AddNeoWorldGateway()` · `MapNeoWorldEndpoints()` (`POST api/world/enter`), 존 서버 `AddNeoWorld().AddEntry()` (`WorldEntryHost`: 디렉터리 등록 · 갱신, 티켓 소비, 잠금 · 중복 접속 kick 과 정리 응답 대기, 제재 kick, 재접속 유예, 존 이동)
- 제재: `Neo.Infrastructure` 에 `IAdditionalConnectionManager`(IRealtimeConnectionManager 와 같은 계약)를 두고 `SanctionService` 가 실시간 연결과 함께 부른다 — 월드는 `WorldConnectionManager` 가 모든 존 서버에 알린다
- 프로토콜: `Kicked`(0x0004, 사유 문자열 `duplicate` · `sanctioned`) · `Transfer`(0x0013), `EnterResult` 코드 6 `WrongServer` · 7 `Busy`, 끊김 사유 `Transferred`(10). 존: 출구(`Exits`), 입장 위치, 세션 바꾸기(재접속)
- 테스트 (메모리 백플레인은 Neo.Framework.Tests, 같은 시나리오 파일을 Redis 로 Neo.Integration.Tests — CI Integration 작업): 실제 Kestrel 존 서버 두 대 + 게이트웨이로 티켓 일회용 · 만료 · 다른 서버, 서버 간 중복 접속 kick(이전 세션이 Kicked · Disconnect 를 받고 잠금이 새 서버로), 제재 kick, 디렉터리 임대 만료 → 서버 제외 · 채널 재배치, 채널 정원 → 다른 서버에 새 채널, 서버 간 존 이동(Transfer → 새 서버 입장 · 도착 위치), 같은 서버 존 이동, 재접속 유예 안(같은 엔터티) · 밖(퇴장 · 잠금 해제). 그 밖에 입장 API(401 · 404 · 503 · 200), 세션 잠금 비교 후 변경 · 만료, 티켓 형식, JSON 왕복, 제재 시 추가 연결 끊기(Identity 테스트), 골든(`Kicked` · `Transfer`)
- 설계와 다르게 / 더 정한 것:
  - kick 사유는 새 `Kicked` 메시지(문자열, Neo.Realtime 과 같음) + 기존 `Disconnect.reason` 둘 다 보낸다
  - 중복 접속에서 이전 서버가 응답하지 않으면 강제로 빼앗지 않고 `Busy` 로 돌려보낸다 (잠금 임대가 끝나면 들어갈 수 있다) — 복사 방지를 우선
  - 존 이동 시 세션 잠금을 대상 서버 앞으로 넘겨 두고(세션 비움) 대상 서버의 첫 입장이 가져간다. 클라이언트가 오지 않으면 잠금 임대가 끝나며 풀린다
  - 디렉터리 배치는 존 서버가 올린 인원으로 한다 (입장 · 퇴장 때 바로 다시 올림). 동시에 몰리면 정원을 잠깐 넘을 수 있고, 존의 `MaxPlayers` 가 상한
  - 캐릭터 저장은 M4 — 지금은 퇴장(kick · 존 이동 · 유예 끝)이 저장 지점 자리다. 캐릭터 해석기의 기본값은 계정 하나 = 캐릭터 하나
  - 개발용 티켓(`dev:`)은 그대로 (개발 환경만), 세션 잠금 없이 들어간다
  - 클라이언트 SDK(`Neo.Client.World` · `@neo/world-client` 의 Transfer · 재접속 처리)는 아직 — M5 샘플과 함께

**M4 에서 한 것** (2026-12-16)

- 캐릭터 엔터티 `NeoWorldCharacter`(테이블 `NeoWorldCharacters`, `modelBuilder.AddNeoWorldCharacters()`) — 진행은 JSON 열 하나(`CharacterProgress`: 퀘스트 · 스킬 · 장비 칸 · 귀속 아이템). Heroes 에 넣고 마이그레이션 `AddWorldCharacters` 4종(SqlServer · MariaDb · PostgreSql · MySql)
- 저장소 `ICharacterStore`(EF · 메모리), 게이트웨이 캐릭터 API(`MapNeoWorldCharacterEndpoints`: 목록 · 만들기 · 지우기 · 지갑), 소유 확인 `StoreWorldCharacterResolver` 가 M3 의 기본 해석기를 바꾼다
- 존 서버 `AddPersistence()`: 입장 때 읽기, 지연 저장(주기 · 바뀐 것만 · 틱에서 위치 스냅숏 → 틱 밖 저장 작업자 · 크기 제한 대기열), 퇴장 · 유예 끝 · kick · 존 이동 · 정상 종료 때 기다려 저장, 행 버전 조건부 UPDATE(충돌이면 로그 · 덮어쓰지 않음)
- `IWorldEconomy`: 골드 드롭을 모아 10초마다 · 퇴장 때 원장 작업 하나, 참조 ID 로 재시도 한 번만. 아이템 지급 · 회수, 거래 = 원장 작업 하나 — 원장(`Neo.Economy`)에 **여러 소유자 작업**(`LedgerOperation.OtherOwnerChanges`)을 더했다 (이미 저장된 한 소유자 작업의 지문은 그대로)
- 프로토콜: `EnterResult` 코드 8 `CharacterUnavailable`
- 테스트: SQLite 파일 DB 로 게이트웨이 + 실제 존 서버 — 입장 때 저장 위치 · 퇴장 저장, 주기 저장(바뀐 것만), 서버 간 존 이동 전 저장 · 골드 반영(대상 서버가 저장본을 읽음), 중복 접속 kick 전 저장, **서버 크래시**(저장 · 반영 없이 멈춤 → 다른 서버로 들어가면 마지막 저장본 · 반영된 골드만, 복사 없음), 정상 종료 · 유예 끝 저장, 버전 충돌, 캐릭터 API. DB 점검(이름 고유 동시 생성 · 상한 · 동시 저장 중 하나만 · 거래 원자성 · 상대 잔액 부족 · 같은 자원 동시 거래 · 응답을 잃은 골드 반영 재시도 한 번만)을 SQLite 와 DB 엔진 4종(CI Integration)에서 같은 파일로. Heroes `MigrationTests` 4종
- 설계와 다르게 / 더 정한 것:
  - 원장 소유자는 **캐릭터 ID**(계정 아님) — 캐릭터마다 골드 · 아이템. 계정 공유 창고는 나중에 (원장 소유자 `account:{id}` 등)
  - 골드 반영 참조 ID 에 프로세스 실행 ID 를 넣었다: `{서버}:{캐릭터}:{실행}.{번호}` (설계의 `{serverId}:{tick}:{이벤트}` 대신 — 같은 서버 ID 로 다시 시작해도 번호가 겹치지 않게)
  - 저장 작업자는 하나(순서대로 — 같은 캐릭터의 버전이 차례로 오른다). 서버당 수천 명 · 45초 간격이면 충분하고, 더 필요하면 캐릭터 ID 로 나눈 작업자 여럿
  - 버전 충돌 뒤에는 그 캐릭터를 더 저장하지 않는다 (다시 읽어 합치지 않음 — 운영 도구가 접속 중에 고친 경우 등). 다음 입장 때 DB 본을 읽는다
  - 존 이동 저장은 도착 맵 · 위치로 한다 (클라이언트가 오지 않아도 다음 입장은 도착지에서)
  - 캐릭터 이름 규칙 · 상한은 설정, 이름 고유는 대문자로 바꾼 열의 고유 인덱스 (DB 엔진마다 다른 정렬 규칙에 기대지 않음). 계정 상한은 동시에 만들면 1개 넘을 수 있다 (세는 쿼리 + 넣기)
  - 거래 · 지갑 메시지는 프로토콜에 넣지 않았다 — 거래 흐름(신청 · 확인)은 게임마다 달라 서버 코드 API(`TradeAsync`)까지, 지갑은 게이트웨이 API(`GET api/world/characters/{id}/wallet`)

**M5 에서 한 것** (2026-12-16)

- C# SDK `Neo.Client.World` (netstandard2.1;net10.0, Client 그룹): `NeoWorld`(캐릭터 목록 · 만들기 · 지우기 · 지갑 · 입장), `WorldConnection`(TCP · WebSocket, 형식별 `On<T>` → Dispatcher, `Send` · `Move`, 자동 `Transfer`, 유예 안 재접속(새 티켓), `Kicked` · `Disconnected`, ping/RTT), `WorldEntities`(보간 버퍼) · `MovementPredictor`(예측 · 보정) — 엔진 독립
- TS SDK `@neo/world-client` (WebSocket, Node 전용 API 없음 — Cocos 네이티브 · 웹): 같은 기능 · 같은 이름
- 봇 도구 `tools/Neo.World.Bots` (C# SDK): 게스트 가입 → 캐릭터 → 입장 → 20Hz 걷기 · 골드 줍기 · 가끔 출구, 클라이언트 수치 + 서버 수치(샘플 `api/wander/stats`)
- 샘플 `samples/World` (Neo Wander): 게이트웨이 + 존 서버 한 프로세스(파일 SQLite), 두 맵 · NPC · 줍는 골드 · 출구, `Wander:SplitMaps` 로 맵 2 를 두 번째 존 서버로. Godot 4 .NET 클라이언트(게스트 · 캐릭터 고르기 · 보간 · 존 이동 · 지갑) + 헤드리스 시나리오 30항목
- 프로토콜: `EntityState.kind`(1 플레이어 · 2 NPC · 3 골드), `GoldPickup`(0x0401). 존: `GoldPickups` · `GoldPerPickup` · `PickupRadius` → `IWorldEconomy.AddGold`
- 테스트: `Neo.Client.Tests` `WorldClientTests` 5개(TCP · WebSocket 입장 · 서로 보기, 서버 간 자동 존 이동, 유예 안 재접속 같은 엔터티, 중복 로그인 kick 은 재접속 안 함, 골드 줍기), TS 가짜 소켓 6개, 샘플 `Neo.Wander.Tests` 6개(CI), Godot 4.7.2 헤드리스 시나리오 — 서버 한 대 TCP 30/30, 서버 두 대 TCP 30/30 · WebSocket 30/30 (로컬)
- **부하 측정** (CI 기준 아님): 개발 PC 12코어 한 대에 서버와 봇 1,000개를 함께, Release, TCP, 20Hz 입력, 100초에 걸쳐 들여보내고 120초 측정. 존 서버는 맵 1(192m × 192m, 채널 정원 200 — 1,000명이면 채널 여럿) · 맵 2, NPC 15 · 20, 골드 60 · 40

| 구성 | 입장 | 틱 p50 | 틱 p95 | 틱 p99 (목표 < 25ms) | 최대 | 밀린 틱 | 서버 CPU (100% = 코어 하나) | 메모리 | 세션당 송신 | RTT p50 / p99 | 보정 | 오류 |
|---|---|---|---|---|---|---|---|---|---|---|---|---|
| 존 서버 1대 | 1,000/1,000 | 2.33ms | 5.86ms | **9.46ms** | 18.5ms | 0 | 270% | 214MB (GC 힙 58MB) | 3.16 KB/s | 3.8 / 6.3ms | 0.28% | 0 |
| 존 서버 2대 + 존 이동 | 1,000/1,000 | 2.70ms | 6.34ms | **9.27ms** | 17.6ms | 0 | 300% | 216MB (GC 힙 58MB) | 3.04 KB/s | 3.9 / 9.3ms | 0.04% | 0 (서버 간 이동 84 · 재접속 0) |

  - 세션당 받는 양 약 3 KB/s (위치 델타 · 확인 · 핑), 보내는 양 약 0.15 KB/s (20Hz 이동). 틱 수치는 모든 존 · 채널의 틱을 합친 분포 (`neo.world.tick.duration`)
  - 봇과 서버가 같은 PC 라 CPU 가 겹친다 — 서버만 따로 두면 더 낮을 것
- 부하에서 찾아 고친 M4 문제: 주기 저장이 위치를 한 명씩 기다리고, 유예 만료를 한 명씩 처리(퇴장 저장 대기)해 갱신 루프가 몇 분 멈춤 → 디렉터리 · 세션 임대 만료 → 새 입장 `no_server` · 남은 세션 kick. 위치는 한꺼번에 묻고 유예 만료는 뒤에서 함께 처리한다 (ARCHITECTURE §5.7)
- 설계와 다르게 / 더 정한 것:
  - 진입점은 `neo.World` 속성이 아니라 `new NeoWorld(neo)` (Neo.Client 가 월드 패키지를 몰라도 되게). TS 도 `new NeoWorld(neo)`
  - **Unity WebGL 용 jslib 월드 전송은 아직** — `IWorldTransport` · `TransportFactory` 자리만 → M5 마무리에서 더했다 (아래). Unity · Godot 전용 어댑터는 따로 만들지 않았다 (기존 Dispatcher · 토큰 저장소로 충분 — Godot 샘플이 그대로 씀)
  - 이동 보정은 받은 확인 위치로 바로 옮기고(snap) 기다리던 입력을 버린다 (다시 적용하지 않음) — `MoveInput` 이 방향이 아니라 절대 위치라 다시 적용할 것이 없다
  - 채팅은 서버에 아직 없어 SDK 에도 넣지 않았다 (기존 `NeoRealtimeConnection` 허브로) → **M5 마무리에서 월드 채팅을 더했다** (아래)
  - `AddNeoWorld` 가 TCP 포트와 함께 `urls` 의 http 주소도 Listen (Kestrel 이 코드 Listen 이 있으면 `urls` 를 무시하던 것)
  - 파일 SQLite 는 1,000명이 한꺼번에 나간 직후 다시 들어오는 것을 감당하지 못한다 (퇴장 저장 · 가입이 한 파일 쓰기에 몰림) — 샘플은 WAL 로 열고, 대량 접속은 서버 DB 로 (샘플 README)
  - 1,000명 서버 두 대 측정은 같은 프로세스의 두 존 서버(메모리 백플레인)로 했다 — 프로세스 · 기계를 나눈 Redis 측정은 아직 → M5 마무리에서 준비만 했다 (아래)

**M5 마무리 — 월드 채팅** (2026-12-17)

- 주변(AOI 3×3 셀 + 시야 반경) · 존 전체 · 귓속말(캐릭터 이름, 다른 존 서버도 — 백플레인 메시지) · 파티(M7 — 서버 간), 세션당 속도 제한 · 길이 제한 · 필터(`IChatFilter`). 자세한 것은 ARCHITECTURE §5.7 "월드 채팅"
- 프로토콜: 자리만 있던 `Chat`(0x0301, 양방향 · mentions)을 `ChatSend`(0x0301) · `ChatMessage`(0x0302) · `ChatResult`(0x0303) 으로 바꿨다 — 스키마 해시가 바뀐다 (이전 클라이언트는 입장에서 SchemaMismatch)
- SDK: C# `Say` · `SayToZone` · `Whisper` · `Chat` · `ChatReceived` · `ChatRejected`, TS 같은 이름(소문자). 샘플: `WanderChatFilter`(가릴 낱말 · 막을 낱말, `Wander:Chat`), Godot 채팅 칸(`/z` 존, `/w 이름` 귓속말)
- 입장 티켓에 캐릭터 이름(`WorldTicket.CharacterName`) — 저장을 끈 존 서버도 귓속말 이름을 안다
- 테스트: 존 단위(시야 반경 안 · 밖, 존 전체), 존 서버 끝까지(필터 가림 · 막음 · 길이 · 빈 본문 · 파티 거절 · 속도 제한), 서버 간 귓속말 시나리오(메모리 백플레인 + Redis 통합), SDK(`WorldClientTests`), 샘플(필터 · 두 번째 존 서버로 귓속말), TS 가짜 소켓, Godot 헤드리스 시나리오 32항목(채팅 2개 추가)
- 찾은 것 (이 작업에서는 고치지 않음): 샘플을 서버 두 대(`SplitMaps`)로 띄우고 Godot 시나리오를 거듭 돌리면 가끔 실패한다.
  - 채팅을 더한 코드: 16번 중 7번 실패 — WebSocket 존 이동 5번, 다른 기기 재입장 응답 없음 1번, 떠난 플레이어가 사라지지 않음 1번
  - 채팅 전 코드(master): 6번 중 1번 실패 — 떠난 플레이어 · kick
  - 존 이동 실패: `Transfer` 뒤 클라이언트가 두 번째 서버에 WebSocket 으로 붙지만, 그 서버의 입장 로그가 없다. 클라이언트는 10초 뒤 끊고 게이트웨이로 다시 들어가려다 실패한다
  - 같은 이동의 SDK 테스트(`Walking_through_the_exit_transfers_to_the_second_zone_server`, WebSocket)는 10/10 통과 — Godot(20Hz 로 걸으며 이동) 에서만 보인다
  - SDK 송신 대기열(끊긴 앞 연결로 보내다 실패하면 대기열을 통째로 비워, 새 연결의 `Enter` 까지 지울 수 있음)을 의심해 고쳐 봤지만 실패율이 그대로라 되돌렸다
  - 원인: 서버가 WebSocket 세션을 닫을 때 마지막 메시지(`Transfer` · `Kicked`)가 가끔 사라졌다 — 아래 "Unity WebGL 월드 전송"에서 고쳤다

**M5 마무리 — Unity WebGL 월드 전송** (2026-12-17)

- `NeoWorldSocket.jslib` + `NeoWebGLWorldTransport`(브라우저 WebSocket 을 `IWorldTransport` 로), `NeoWorldUnity.Options()` 가 플랫폼에 맞게 고른다. Unity 6 WebGL 빌드 · 헤드리스 Chrome 으로 샘플 서버(존 서버 두 대)에 27항목, 6번 모두 통과 (ARCHITECTURE §6.5)
- WebGL 에서 SDK 가 멈추던 것: 스레드 풀 · 타이머가 없어 `Task.Run` · `Task.Delay` · `CancelAfter` · 비동기 이어짐이 실행되지 않았다 → `WorldConnectionOptions.SingleThreaded` · `Delay` 를 더했다 (데스크톱 · 모바일 동작은 그대로)
- 찾아 고친 서버 문제: WebSocket 세션을 닫을 때(존 이동 · kick · 서버 종료) 받기를 취소했는데, .NET WebSocket 은 받기가 취소되면 연결을 끊어(Abort) 함께 보내던 마지막 메시지(`Transfer` · `Kicked` · `Disconnect`)가 가끔 클라이언트에 닿지 못했다. 클라이언트는 그냥 끊긴 줄 알고 게이트웨이로 다시 들어가 — 존 이동이 늦거나, kick 된 쪽이 다시 들어가 새 연결을 밀어냈다
  - 이제 닫기는 남은 메시지 · 닫기 프레임을 보내고 상대의 닫기 응답을 2초까지 기다린다 (`WebSocket_close_delivers_the_last_messages_and_a_close_frame` — 고치기 전 코드는 3번 모두 실패)
  - 월드 채팅 PR 에서 적은 Godot 서버 두 대 시나리오의 간헐 실패(WebSocket 존 이동 · 다른 기기 재입장)가 이것이다: 고친 서버로 Godot 시나리오 WebSocket 4번 · TCP 2번 모두 30/30

**M5 마무리 — 프로세스를 나눈 Redis 부하 측정: 준비만, 측정은 미룸** (2026-12-17) → 2026-12-18 측정했다 (아래 "프로세스를 나눈 Redis 부하 측정")

- 샘플을 프로세스로 나눌 수 있게 했다: `Wander:Role` = `Gateway`(게스트 로그인 · 캐릭터 · 입장 티켓만) · `Zone`(존 서버만, 맵은 `Wander:Maps`), 기본 `All` 은 그대로
- 대량 접속용 서버 DB: `Wander:DatabaseProvider = SqlServer` + `ConnectionStrings:Wander` (파일 SQLite 대신 — 여러 프로세스가 한 DB 를 쓴다). 로컬 SQL Server 2022(통합 인증)로 봇 50개 20초: 입장 50/50 · 오류 0 · 틱 p99 6.4ms (한 프로세스 · 메모리 백플레인)
- **측정하지 않은 것**: 게이트웨이 + 존 서버 두 대를 따로 띄우고 실제 Redis 백플레인으로 봇 1,000개. 개발 PC 에 Redis(Docker · WSL · Memurai)가 없어 미뤘다 — CI(Redis 서비스 컨테이너)나 서버에서 할 일. 절차는 샘플 README "프로세스 나누기"

**M5 마무리 뒤 — 입장 직후 `Zone` 보장** (2026-12-17)

- 머지 뒤 master Release 에서 샘플 존 이동 테스트가 `NullReferenceException` — `EnterAsync` 가 `EnterResult` 에서 끝나고 `ZoneInfo` 는 바로 뒤에 와서, 그 사이에 `Zone` 이 null 이었다 (메인 스레드가 늦게 도는 게임에서도 같다)
- 서버 순서는 그대로 (존 틱에서 `EnterResult` → `ZoneInfo` 를 잇달아 보낸다). SDK(C# · TS)가 허락 뒤 `ZoneInfo` 까지 메인 스레드에서 적용한 뒤에 입장 · 존 이동 · 재접속을 끝낸다. 그 사이 끊기면 지금처럼 실패, 거절 · 시간 초과도 그대로
- 테스트: 메인 스레드를 늦게 도는 디스패처(C#) · `ZoneInfo` 를 늦게 보내는 가짜 서버(TS)로 입장 직후 · 서버 간 이동 직후 `Zone` — 고치기 전 코드에서는 실패

**프로세스를 나눈 Redis 부하 측정** (2026-12-18)

- 구성: 개발 PC 12코어 한 대에 게이트웨이 1 · 존 서버 2(맵 1 · 맵 2) **별도 프로세스** + 봇 프로세스 + SQL Server 2022 + Redis 8.12.2(Docker). 백플레인 · 티켓 · 세션 잠금 · 디렉터리 · 요청 제한(`Neo:Web:RateLimit:Store = Redis`)을 Redis DB 15 에, 회원 · 원장 · 캐릭터를 SQL Server 한 DB 에. Release, TCP, 20Hz, 서버 GC
- 봇: 1,000 은 60초 · 2,000 은 90초에 걸쳐 들여보내고 120초 측정. 출구로 가는 확률 분당 1(서버 간 존 이동). 측정 60초에 **재접속 물결** — 봇 30%의 연결을 갑자기 끊는다 (`--drop-at` · `--drop-fraction`, 서버는 닫기 없이 끊김을 보고 SDK 가 유예 안에 다시 들어온다)
- 봇 도구에 더한 것: 재접속 물결, 존 이동 시간(Transfer → 새 서버 입장), 프로세스마다 서버 수치(`--stats` 여러 번)

| 봇 | 입장 | 서버 간 존 이동 (p50 / p99) | 재접속 물결 끊음 → 돌아옴 (p50 / p99) | RTT p50 / p99 | 오류 | Redis 명령 · 지연 (평균 / 최대) |
|---|---|---|---|---|---|---|
| 1,000 | 1,000/1,000 | 1,894 (40 / 1,957ms) | 312 → 312 (264 / 558ms) | 1.7 / 4.3ms | 0 | 2,368/s · 0.41 / 3.6ms |
| 2,000 | 2,000/2,000 | 939 (50 / 3,568ms) | 643 → 643 (624 / 1,567ms) | 3.9 / 8.2ms | 0 | 3,759/s · 0.30 / 0.6ms |

| 봇 | 프로세스 | 플레이어 | 틱 p50 / p95 / **p99** / 최대 | 밀린 틱 | CPU (100% = 코어 하나) | 메모리 (GC 힙) |
|---|---|---|---|---|---|---|
| 1,000 | 게이트웨이 | — | — | — | 46% | 219MB (60MB) |
| 1,000 | 존 서버 1 (맵 1, 채널 여러 개) | 383 | 1.27 / 4.97 / **6.58** / 15.2ms | 0 | 147% | 194MB (51MB) |
| 1,000 | 존 서버 2 (맵 2) | 617 | 2.84 / 6.01 / **30.5** / 42.1ms | 0 | 85% | 210MB (35MB) |
| 2,000 | 게이트웨이 | — | — | — | 100% | 245MB (86MB) |
| 2,000 | 존 서버 1 (맵 1) | 1,439 | 2.05 / 6.46 / **9.33** / 18.1ms | 0 | 275% | 239MB (95MB) |
| 2,000 | 존 서버 2 (맵 2) | 561 | 3.82 / 20.7 / **31.4** / 54.0ms | 0 | 43% | 202MB (40MB) |

- 비교 (같은 PC, 한 프로세스 · 메모리 백플레인, M5): 존 서버 1대 p99 9.46ms · 2대 9.27ms. 프로세스를 나누고 Redis 를 써도 플레이어가 많은 존 서버의 p99 는 같은 범위다 (1,000: 6.6ms · 2,000: 9.3ms). 밀린 틱은 모두 0 (20Hz = 50ms 예산)
- 존 서버 2 의 p99 30ms 대 · 존 이동 p99 2~3.6초는 플레이어가 적은 쪽인데도 나왔다 — 같은 PC 에서 봇 · SQL Server · 존 서버 1 이 CPU 를 70~80% 쓰는 동안이라 (호스트 CPU 측정), 서버를 따로 두면 줄 것으로 본다. 2,000 에서 봇 입력이 초당 4만이 아닌 1.5만에 그친 것도 봇 프로세스가 CPU 를 다 쓴 탓 — 2,000 은 하한
- 세션당 받는 양 3.8~4.9 KB/s · 보내는 양 0.07~0.19 KB/s. 존 서버 송신은 플레이어가 몰린 쪽 2.95~3.24 KB/s/세션
- Redis: 1,000명에 약 2,400 명령/s (세션 임대 갱신 Lua — 3초마다 세션마다 1 · 안의 HGET · PEXPIRE, 입장 · 존 이동 티켓 SETEX · GETDEL, 디렉터리), 2,000명에 약 3,800/s. 지연 평균 0.3~0.4ms, Redis CPU 3~4%, 메모리 3MB — 여유가 크다
- 원장: 측정 뒤 DB 의 골드 합 = 봇이 주운 골드 (1,000: 4,897 / 봇이 센 4,896, 2,000: 2,765 / 2,763 — 봇이 끝날 때 못 받은 줍기 알림)
- **부하에서 찾아 고친 것** (모두 회귀 테스트 — 고치기 전 코드에서 실패):
  1. **같은 서버에 다시 온 캐릭터의 골드가 원장에 반영되지 않았다**: 골드 참조 ID 의 번호를 캐릭터 계정마다 셌는데 퇴장 때 계정을 내려, 다시 들어온(재접속 물결 · 존 이동으로 돌아온) 캐릭터가 같은 번호(`.1`)를 다른 양으로 써 `economy.reference_conflict` — 계속 재시도하다 퇴장 때 버려졌다. 번호를 프로세스 전체로 센다
  2. **존 이동 직후 주기 저장이 출발 맵 위치로 다시 썼다**: 주기 저장(`SaveDirtyAsync`)이 위치를 묻는 동안 그 플레이어가 존 이동하면, 퇴장 저장(도착 맵) 뒤에 출발 맵 위치를 적고 한 번 더 썼다 — 잠금을 넘긴 뒤라 도착 서버의 저장이 버전 충돌로 막히고(그 세션 진행을 더 저장하지 않음) 다음 접속은 출발 맵으로. 퇴장 저장이 캐릭터를 닫고(`WorldCharacterState.Close`), 닫힌 캐릭터는 주기 저장 위치 · 쓰기를 무시한다
  3. **존 서버 하나에 1,400명이면 퇴장 저장이 5초를 넘겨 잠금이 저장 전에 넘어갔다**: 주기 저장 대기열(1,024)이 차 있으면 퇴장 저장이 그 뒤에 줄을 서 시간을 넘기고, 다음 서버가 옛 저장본을 읽었다 (2.와 같은 충돌). 퇴장 · 존 이동 · kick 저장은 따로 줄을 서서 먼저 쓴다. "대기열이 가득 찼다" 경고는 캐릭터마다가 아니라 한 번에 (2,000명 측정에서 2,895줄이었다)
- 실행 방법: 샘플 README "프로세스 나누기"

**M6 탭 타깃 전투 한 조각** (2026-12-18) — §11-A ① 에 맞춰 TCP 20Hz 그대로, 판정은 모두 존 틱에서. PR 셋으로 나눴다 (전투 · AI → 보상 · 가방 · SDK → 샘플 · 부하)

- 프로토콜: 0x05xx 전투(`TargetSelect` · `TargetInfo` · `UseSkill` · `SkillResult` · `CombatEvent` · `Vitals` · `Died` · `Respawn` · `Respawned`), 0x06xx 성장 · 가방(`Progress` · `LootReceived` · `Inventory` · `Equip` · `Unequip` · `EquipResult` · `Stats`). 골든 파일로 C# · TS 바이트 비교
- 서버: 스킬 · 몬스터 · 아이템은 데이터(`Neo:World:Combat`), 타깃 검증(있음 · 살아 있음 · 사거리 · AOI 에서 보임) · 쿨다운 · 글로벌 쿨다운 · 피해 · 죽음 · 부활 · 전투 밖 회복. 몬스터 AI 는 대기 → 어그로 · 맞으면 추격(막히면 충돌 격자 A*) → 공격 → 리시(돌아가는 동안 무적 · HP 회복) → 시체 → 다시 생김. 전투 · AI 틱도 할당 0 (테스트)
- 보상: 경험치 · 레벨 업(캐릭터에 저장), 골드(기존 묶음 반영), 드롭은 원장에 바로(`world.loot`, 잡을 때마다 참조 ID — 실패하면 같은 참조로 다시). 가방은 원장 잔액, 장비는 가방에 있는 것만 · 칸 검증 · `CharacterProgress.Equipped` 에 저장 · 능력치에 반영. 보상 메시지는 존 큐를 거쳐 입장 응답 뒤에 간다 (§10 "입장 직후 `Zone` 보장" 유지)
- SDK: C# `WorldConnection.Combat` · TS `connection.combat` + `SelectTarget` · `UseSkill` · `Respawn` · `Equip` · `Unequip`. 샘플: 초원 슬라임 · 숲 늑대, Godot HP 바 · 타깃(클릭 · Tab) · 스킬 바(쿨다운) · 가방 패널. 헤드리스 시나리오(서버 두 대) TCP 41/41 · WebSocket 41/41
- 파티는 M7 로 미뤘다 (경험치 · 드롭 나눔, 파티 채팅 — 채팅의 파티 채널 자리는 이미 있다) → 아래 M7

부하 (같은 PC · 같은 구성: 게이트웨이 1 · 존 서버 2 별도 프로세스, Redis DB 15, SQL Server, Release, TCP 20Hz). 봇 1,000 — 60초에 걸쳐 들여보내고 120초 측정, 출구 분당 1, 60초에 재접속 물결 30%, **절반은 사냥**(`--hunt 0.5`: 가까운 몬스터를 타깃 → 다가가 쿨다운마다 스킬 → 쓰러지면 부활)

| 항목 | 결과 |
|---|---|
| 입장 · 오류 | 1,000/1,000 · 0 |
| 이동 입력 · 보정 | 952,607 · 296 (0.03%) |
| 전투 (봇이 센 것) | 스킬 3,611 (성공 783 · 이미 죽음 2,828) · 처치 400 · 봇 죽음 0 |
| 보상 | 경험치 8,000 · 레벨 업 47 · 드롭 아이템 메시지 493 |
| 서버 간 존 이동 (p50 / p99) | 247 (49 / 5,921ms) |
| 재접속 물결 끊음 → 돌아옴 (p50 / p99) | 312 → 312 (699 / 1,053ms) |
| RTT p50 / p99 | 3.1 / 7.7ms |
| 세션당 받음 · 보냄 | 5.0 · 0.08 KB/s |

| 프로세스 | 플레이어 | 틱 p50 / p95 / **p99** / 최대 | 밀린 틱 | CPU (100% = 코어 하나) | 메모리 (GC 힙) |
|---|---|---|---|---|---|
| 게이트웨이 | — | — | — | 103% | 220MB (62MB) |
| 존 서버 1 (맵 1, 채널 5개) | 832 | 3.02 / 8.03 / **11.4** / 104ms | 1 | 267% | 198MB (50MB) |
| 존 서버 2 (맵 2) | 168 | 2.00 / 4.37 / **5.63** / 56ms | 0 | 36% | 195MB (46MB) |

- 비교: 전투 없는 같은 측정(§10 "프로세스를 나눈 Redis 부하 측정", 1,000명)에서 플레이어가 많은 쪽 p99 6.6ms · 존 서버 1대 한 프로세스(M5) 9.46ms. 사냥을 더하면 존 서버 1 의 p99 가 11.4ms 로 올랐다 — 여전히 20Hz 예산(50ms)의 4분의 1이고 M5 기준(p99 < 25ms) 안. 밀린 틱은 1번 (최대 104ms)
- "이미 죽음"(코드 3)이 성공보다 많은 것은 사냥 봇이 초원 채널마다 약 100명씩 슬라임 30마리를 두고 다투기 때문이다 — 한 마리가 죽으면 그것을 노리던 봇들이 한 번씩 받는다 (봇은 받으면 다른 사냥감으로)
- 원장 · 저장 확인 (측정 뒤 DB): 젤리(드롭 확률 1) 잔액 합 414 · 나무 검 101 — 봇이 센 처치 400 · 드롭 메시지 493 보다 조금 많은 것은 재접속 물결 · 끝날 때 봇이 받지 못한 알림. 캐릭터 레벨 합 1,107 = 캐릭터 1,060 + 레벨 업 47 (정확히 같다)
- 존 이동 p99 5.9초는 전투 없는 측정(1,957ms)보다 길다 — 같은 PC 에서 봇 1,000 · 서버 3 · SQL Server 가 함께 도는 동안이라 따로 나눠 보지 않았다 (다음 측정에서 서버를 다른 기계로)
- **부하 · 샘플에서 찾아 고친 것** (회귀 테스트):
  1. **게이트웨이와 존 서버를 한 프로세스에 띄우면 `Neo:World` 가 두 번 묶여 목록이 두 배**가 됐다 (`AddNeoWorldGateway` + `AddNeoWorld` — `Zones` 도 두 배였지만 앞의 것만 써서 드러나지 않았고, `Combat:Items` 는 겹치는 ID 로 시작 검증에 걸렸다). 한 번만 묶는다
  2. **길을 못 찾은 몬스터가 틱마다 A* 를 돌았다**: 다시 찾는 조건이 "따라갈 길이 없으면 바로"라 실패(길 0)도 다음 틱에 다시 — 펼치는 칸 4,096 을 틱마다. 실패하면 다음 차례(10틱)까지 제자리
- 실행 방법: 샘플 README "프로세스 나누기" (`--hunt`, M7 은 `--party`). 실행 폴더에서 띄워야 `appsettings.json` 을 읽는다 (README 를 고쳤다)

**M7 파티 · 파티 던전** (2026-12-20) — PR 넷으로 쌓았다 (파티 → 인스턴스 던전 → SDK → 샘플 · 부하)

- 프로토콜 0x07xx: `PartyInvite` · `PartyInvited` · `PartyRespond` · `PartyLeave` · `PartyKick` · `PartyPromote` · `PartySetLoot` · `PartyState`(버전 · 파티장 · 분배 · 파티원) · `PartyVitals`(파티원 맵 · 인스턴스 · 위치 · HP%) · `PartyResult`(동작 · 코드). 골든 파일로 C# · TS 바이트 비교
- **원본은 파티 저장소** (`IWorldPartyStore` — 메모리 · Redis `party:{id}` · `party-of:{user}` · `party-invite:{to}:{from}`). 바꾸는 서버가 버전을 확인하며 쓰고(충돌이면 다시 읽어 다시), 모든 서버에 백플레인으로 알린다 — 메시지 순서가 바뀔 수 있어 서버는 본 버전 이하를 버린다. 서버는 자기 플레이어가 든 파티만 들고 있다
- 초대는 이름으로 (귓속말처럼 이 서버에 없으면 모든 서버에 묻는다), `InviteLifetime` 30초 · 한 번. 존 이동 · 재접속 유예로는 빠지지 않고, 로그아웃(유예 끝) · 제재로 나가면 떠난다. 파티장이 떠나면 다음 사람, 한 명 남으면 해산
- 위치 · HP: 서버마다 `VitalsInterval`(1초)에 한 번 자기 파티원 것을 묶어 (다른 서버의 파티원이 있을 때만 백플레인). 파티 채팅은 채팅 채널 4 (파티가 없으면 `NoParty`)
- **경험치 나누기**: 잡은 사람과 같은 존 · `ShareRadius`(50m) 안의 파티원끼리 나눈다, 사람이 늘 때마다 `ExpBonusPerMember`(10%) 더. **드롭 분배**: 자유(잡은 사람) · 차례(그 자리에 있는 파티원 차례로). AOI 송신 예산은 파티원을 먼저 채운다
- **파티 던전 (인스턴스)**: 출구에 `Instance: Party`(또는 `Solo`) · `MinLevel` · `RequireParty`, 맵에 `InstanceOnly` · `ReturnMapId/X/Z`
  - 파티장이 먼저 들어가 연다 (파티원이 먼저 오면 `LeaderFirst`, 출구 바깥으로 되돌림). 파티원은 같은 인스턴스로 — 다른 존 서버에 있어도 인스턴스 자리 저장소(`IWorldInstanceStore` — Redis `instance:{owner}:{map}`, 임대 30초)로 찾는다. 파티가 없으면 혼자 쓰는 인스턴스
  - 비고 `EmptyTimeout`(60초)이 지나면 닫고 자리를 지운다. 던전 안에서 저장하면(로그아웃 · 서버 종료) 돌아올 곳(`ReturnMapId`)에 저장 — 인스턴스는 남지 않으므로
- SDK: C# `WorldConnection.Party` · TS `connection.party` (파티원 · 파티장 · 분배 · 받은 초대 · 위치/HP, 이벤트), `InviteToParty` · `RespondPartyInvite` · `LeaveParty` · `KickFromParty` · `PromoteToLeader` · `SetPartyLootRule` · `SayToParty`
- 샘플: 숲의 동굴(맵 3, 파티 던전 · 늑대 굴), Godot 파티 패널(초대 · 수락/거절 · 위임 · 강퇴 · 파티원 HP/맵) · `/p` 파티 채팅 · 지도에 파티원 테두리. 헤드리스 시나리오(서버 두 대) TCP 52/52 · 51/51 · WebSocket 51/51 ×2

부하 (같은 PC · M6 와 같은 구성: 게이트웨이 1 · 존 서버 2 별도 프로세스, Redis DB 15, SQL Server, Release, TCP 20Hz). 봇 1,000 — 60초에 걸쳐 들여보내고 120초 측정, 출구 분당 1, 60초에 재접속 물결 30%, 절반 사냥, **40%(400명)는 4명 파티 100개**(`--party 0.4 --party-size 4`: 파티장이 이름으로 초대 · 나머지 수락, 파티장은 가끔 파티 채팅, 숲에서 동굴 던전으로 자주)

| 항목 | 결과 |
|---|---|
| 입장 · 오류 | 1,000/1,000 · 0 |
| 이동 입력 · 보정 | 1,017,907 · 658 (0.06%) |
| 파티 | 100개 모두 모임 — 첫 초대 → 4명 (p50 / p99) 70 / 105ms (파티원이 다른 존 서버에 있어도). 초대 300 · 수락 300, 던전 `LeaderFirst` 84 |
| 파티 수신 (봇이 센 것) | 파티 채팅 1,024 · 위치/HP 49,992 · 던전(인스턴스) 입장 21 |
| 전투 · 보상 | 스킬 2,433 (성공 1,142) · 처치 598 · 경험치 12,280 · 레벨 업 57 · 드롭 메시지 751 |
| 서버 간 존 이동 (p50 / p99) | 313 (39 / 103ms) |
| 재접속 물결 끊음 → 돌아옴 (p50 / p99) | 312 → 312 (451 / 996ms) |
| RTT p50 / p99 | 3.5 / 9.8ms |
| Redis (DB 15) | 초당 약 1,900 명령 · 평균 2.1µs (가장 느린 명령 평균 29µs) |

| 프로세스 | 틱 p50 / p95 / **p99** / 최대 | 밀린 틱 | CPU (100% = 코어 하나) | 메모리 (GC 힙) |
|---|---|---|---|---|
| 게이트웨이 | — | — | 83% | 215MB (46MB) |
| 존 서버 1 (맵 1) | 3.01 / 8.68 / **12.1** / 38.5ms | 1 | 228% | 245MB (69MB) |
| 존 서버 2 (맵 2 · 3 동굴) | 0.01 / 1.29 / **3.50** / 6.6ms | 0 | 25% | 235MB (93MB) |

- 비교: 파티 없는 같은 측정(M6)에서 존 서버 1 p99 11.4ms — 파티 100개 · 위치/HP 묶음(초당 한 번) · 파티 채팅을 더해도 12.1ms, 20Hz 예산(50ms)의 4분의 1. 봇 세션당 받음 4.7KB/s (M6 5.0KB/s) — 위치/HP 묶음은 작다
- 존 이동 p99 103ms 는 M6 측정(5.9초)보다 훨씬 짧다 — 앞 측정의 긴 꼬리는 같은 PC 의 CPU 경쟁으로 봤고, 이번에는 다시 나오지 않았다 (같은 구성 1회차에서는 p99 5.4초가 한 번 나왔다 — 아직 같은 PC 측정의 흔들림 범위로 본다)
- 원장 · 저장 확인 (측정 뒤 DB): 캐릭터 2,000 (두 번 돌림) 중 동굴(맵 3)에 저장된 것 0 — 던전에서 나간 봇은 모두 숲으로 저장됐다
- 게이트웨이를 처음 띄운 직후 요청 제한의 Redis 호출이 한 번 시간 초과했다 (요청은 허용으로 처리 — 설계대로)
- **찾아 고친 것**: 봇 도구의 파티 모임 시간 — 첫 파티원이 들어올 때 시작 시각을 지워 "모임 0" 으로 셌다 (도구만의 문제, 서버는 정상)
- 실행 방법: 샘플 README "프로세스 나누기" (`--party`). 존 서버 2 가 맵 3(동굴)도 맡아야 한다 (`--Wander:Maps:1=3`)

## 11. 결정할 것

| # | 질문 | 선택지 | 추천 | 결정 |
|---|---|---|---|---|
| **A** | 어떤 전투 방식을 기준으로 하나 (전송 · 틱이 여기서 정해진다) | ① 탭 타깃 / 가벼운 논타깃 (PC · 모바일 MMORPG 대부분) ② 빠른 액션 논타깃 ③ 모바일 자동 전투 중심 | **①** — TCP 20Hz 로 충분하고, ②가 필요해지면 M6 에서 UDP 를 더한다 | **① 확정** (Neo, 2026-12-16) |
| **B** | 월드 분할 | ① 존 + 채널 + 인스턴스 ② 심리스 대륙 | **①** — ②는 경계 복제 · 핸드오프 때문에 비용이 몇 배. 나중에 존 단위를 잘게 나누는 것으로 대신할 수 있다 | 추천안으로 진행 (바꾸려면 알려 주세요) |
| **C** | 패킷 직렬화 | ① 자체 스키마 + Neo.CodeGen ② Protobuf ③ MessagePack/MemoryPack | **①** (§5.2) | 추천안으로 진행 (바꾸려면 알려 주세요) |
| **D** | 원시 TCP 암호화 | ① 평문 + 패킷 HMAC ② TLS ③ 없음 | **②** — Kestrel 이 처리해 구현 비용이 거의 없고, 모바일 · 공용 망에서 안전. CPU 부담은 M5 에서 측정 | 추천안으로 진행 (바꾸려면 알려 주세요) |
| **E** | 원장에 넣을 아이템 범위 | ① 거래 가능 아이템 전부 ② 재화 · 캐시 아이템만 | **①** — 복사 · 롤백 사고가 거래 가능 아이템에서 난다 | 추천안으로 진행 (바꾸려면 알려 주세요) |
| **F** | 첫 샘플 클라이언트 엔진 | Unity · Godot · Cocos | Godot (Clicker · Chess 와 같은 흐름, 헤드리스 CI 가능) | 추천안으로 진행 (바꾸려면 알려 주세요) |

## 12. 위험과 열어 둔 문제

- **GC 일시 정지**: .NET 서버 GC 는 대부분 수 ms 이내지만 큰 힙에서 튈 수 있다 — M5 에서 틱 p99 와 GC 정지를 같이 측정한다. 필요하면 존 서버를 여러 프로세스로 나눠 힙을 작게 둔다.
- **존 서버 장애**: 메모리 상태(마지막 저장 이후 진행)를 잃는다. 원장 자산은 잃지 않는다. 디렉터리 임대가 끝나면 그 서버의 존을 다른 서버에 다시 배치하고 세션 잠금을 푼다.
- **치트**: 서버 권위 + 속도 · 쿨다운 검증으로 이동 · 스킬 치트를 막는다. 클라이언트 변조 탐지는 범위 밖.
- **Unity WebGL · Cocos 웹**: WebSocket 만 가능 — TCP 와 같은 프레임을 WebSocket 바이너리 메시지에 싣는다.
- `Neo.Realtime` 의 Redis 백플레인 · 여러 서버 KickPrevious 는 아직 통합 테스트가 없다 (ARCHITECTURE §13). 월드 세션 잠금은 별도로 만들고 테스트한다.
