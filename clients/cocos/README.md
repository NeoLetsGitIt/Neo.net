# Neo.net — Cocos Creator 어댑터

Cocos Creator **3.8+** 게임에서 Neo.net 서버(로그인 · 게스트 · Apple/Google · 엔티티 API · 실시간)를 부르는 방법.
SDK 본체는 npm 패키지 `@neo/game-client` (React 없음, 웹 · Cocos 네이티브 · Node 공통) 이고, 이 폴더는 Cocos 연결부와 예시다.

> **엔진 검증: Cocos Creator 3.8.8 웹(web-desktop) 빌드** — 배포본 `@neoletsgitit/game-client` 를 받은 프로젝트에서 어댑터로 실제 서버에 가입 · 로그인 · `sys.localStorage` 토큰 저장과 복원 · 허브 연결과 푸시 · 게스트(같은 기기 → 같은 계정)까지 확인했다.
> Android · iOS 네이티브 빌드는 아직 확인하지 않았다. 이 저장소의 CI 는 엔진 없이 `cc` 형식 스텁(`types/cc.d.ts`)으로 형식만 검사한다 (`npm run typecheck:cocos`).

| 파일                           | 내용                                                                                                    |
| ------------------------------ | ------------------------------------------------------------------------------------------------------- |
| `assets/neo/NeoCocos.ts`       | `createCocosNeoClient` — 토큰 · 게스트 자격 증명을 `sys.localStorage` 에, 기기 이름 · 언어를 `sys` 에서 |
| `assets/neo/NeoLoginSample.ts` | 예시 컴포넌트: 로그인 / 게스트 → 실시간 허브 연결 → 서버 푸시를 Label 에 표시                           |
| `types/cc.d.ts`                | 엔진 없이 tsc 로 검사하기 위한 스텁 — 게임 프로젝트에는 복사하지 않는다                                 |

## 1. 설치 (npm)

Cocos Creator 3.x 는 프로젝트 루트의 `node_modules` 를 번들에 넣는다. 게임 프로젝트 루트(`package.json` 이 있는 곳)에서:

```bash
# GitHub Packages (@neoletsgitit) — .npmrc 에 @neoletsgitit:registry=https://npm.pkg.github.com 와 토큰 (docs/DISTRIBUTION.md)
npm install "@neo/game-client@npm:@neoletsgitit/game-client@^1.2.0"   # 버전은 서버의 NeoVersion 과 같게
npm install @microsoft/signalr            # 실시간을 쓸 때만
npm install @microsoft/signalr-protocol-msgpack   # MessagePack 허브 프로토콜을 쓸 때만
```

별칭(`@neo/game-client`)으로 설치하므로 코드의 import 는 이 저장소와 같다. 그 다음 `assets/neo/` 의 두 파일을 게임의 `assets/neo/` 로 복사한다.
서비스 API 가 Neo.CodeGen 모델로 만들어졌다면 `outputs.tsClient` 로 생성한 `<도메인>Api.g.ts` 도 assets 아래에 두면 된다 (docs/ENTITY_CODEGEN.md §11.7).

## 2. 사용

```ts
import { createCocosNeoClient } from "./neo/NeoCocos";
import { NeoRealtimeConnection } from "@neo/game-client/realtime";
import { sys } from "cc";

const neo = createCocosNeoClient({ baseUrl: "https://api.example.com" });

if (!(await neo.auth.restore())) {
  // 지난번 세션 이어가기 (리프레시 토큰)
  const r = await neo.auth.loginAsGuest(); // 기기 자격 증명은 sys.localStorage 에 — 같은 기기면 같은 계정
  if (!r.isSuccess) console.warn(r.error.code, r.error.message);
}

const page = await neo.get<{ items: unknown[] }>("api/heroes?page=1"); // 실패도 예외 대신 ApiResult

const hub = new NeoRealtimeConnection(neo, "/hubs/heroes", { webSocketsOnly: sys.isNative });
hub.on<{ name: string }>("heroes.registered", (hero) => console.log(hero.name));
hub.onKicked(() => console.log("다른 기기에서 접속"));
await hub.start();
```

- 액세스 토큰은 만료 60초 전 · 401 응답 때 자동 갱신된다 (동시에 여러 요청이 와도 한 번만). 갱신이 거절되면 `neo.auth.onSessionEnded` 가 `"expired"` 로 불린다.
- 게스트를 정식 계정으로: `neo.auth.upgradeGuest(email, password)` 또는 `neo.auth.linkIdToken("Apple" | "Google", idToken)` — 같은 사용자 ID 로 진행 상황이 이어진다.
- Apple / Google 로그인: 네이티브 플러그인이 준 ID 토큰을 `neo.auth.loginWithIdToken("Google", idToken)` 에 넘긴다.

## 3. 플랫폼별 주의

| 항목               | 웹 (브라우저)                           | 네이티브 (JSB: Android · iOS · Windows · macOS)                               |
| ------------------ | --------------------------------------- | ----------------------------------------------------------------------------- |
| HTTP               | `fetch`                                 | `fetch` 가 없으면 SDK 가 자동으로 `XMLHttpRequest` 로 보낸다                  |
| 저장소             | `localStorage`                          | `sys.localStorage` (엔진이 앱 데이터 폴더에 저장)                             |
| 실시간             | 협상 후 WebSocket (끊기면 SSE · 롱폴링) | `webSocketsOnly: true` — 협상 없이 WebSocket 으로 바로 (서버 WebSockets 필수) |
| 게스트 비밀값 난수 | `crypto.getRandomValues`                | 엔진에 따라 없을 수 있다 → 아래처럼 `randomBytes` 를 넣는다                   |

네이티브에 `crypto.getRandomValues` 가 없으면 `loginAsGuest` 가 오류를 낸다. 안전한 난수(Android `SecureRandom`, iOS `SecRandomCopyBytes`)를
`native.reflection` 등으로 받아 넣는다 — `Math.random` 은 쓰지 않는다 (게스트 비밀값이 곧 계정 비밀번호다):

```ts
const neo = createCocosNeoClient({
  baseUrl: "https://api.example.com",
  randomBytes: (n) => myNativeSecureRandom(n), // Uint8Array(n)
});
```

- 웹 빌드의 CORS: 서버의 `Neo:Cors` 에 게임 페이지 출처를 넣는다. SDK 는 쿠키를 보내지 않는다 (`credentials: "omit"`, Bearer 토큰만).
- HTTP(평문) 서버: Android 9+ · iOS ATS 는 기본으로 막는다 — 개발 중에만 예외를 두고 배포는 HTTPS.
- 번들 크기: `@microsoft/signalr` 는 실시간을 쓰는 장면에서만 import 하면 (`@neo/game-client/realtime`) 나머지는 그것 없이 동작한다.

## 4. 이 폴더 검사

```bash
cd clients
npm run typecheck:cocos     # tsc -p cocos (cc 스텁 + @neo/game-client 소스)
```
