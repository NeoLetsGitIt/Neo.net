// Cocos Creator 3.8+ 어댑터 — @neo/game-client 를 Cocos 의 저장소(sys.localStorage) · 플랫폼 정보에 연결한다.
// clients/cocos/assets/neo/NeoCocos.ts 를 그대로 복사했다 (어댑터를 쓰는 방법 — clients/cocos/README.md).
//
//   const neo = createCocosNeoClient({ baseUrl: "https://api.example.com" });
//   await neo.auth.restore();                      // 지난번 로그인 이어가기
//   if (!neo.auth.isSignedIn) await neo.auth.loginAsGuest();
import {
  type DeviceCredentialStore,
  NeoClient,
  type NeoClientOptions,
  type RandomBytes,
  StorageDeviceCredentialStore,
  type StorageLike,
  StorageTokenStore,
  type TokenStore,
} from "@neo/game-client";
import { sys } from "cc";

/** sys.localStorage — 웹은 브라우저 localStorage, 네이티브(JSB)는 엔진이 앱 데이터 폴더에 저장한다. */
export function cocosStorage(): StorageLike {
  return sys.localStorage;
}

/** 토큰 저장소 (sys.localStorage, 키 "neo.tokens"). 리프레시 토큰이 들어 있으므로 기기 밖으로 내보내지 않는다. */
export function cocosTokenStore(key = "neo.tokens"): TokenStore {
  return new StorageTokenStore(cocosStorage(), key);
}

/** 게스트 기기 자격 증명 저장소 (sys.localStorage, 키 "neo.device"). 지우면 게스트 계정을 다시 찾을 수 없다. */
export function cocosDeviceCredentialStore(key = "neo.device"): DeviceCredentialStore {
  return new StorageDeviceCredentialStore(cocosStorage(), key);
}

/** 세션 목록에 보일 기기 이름 — 예: "Cocos Android 14 (native)" */
export function cocosDeviceName(): string {
  return `Cocos ${sys.os} ${sys.osVersion} (${sys.isNative ? "native" : sys.isBrowser ? "web" : sys.platform})`;
}

/**
 * Cocos 용 NeoClient. 저장소 · 기기 이름 · 언어를 Cocos 값으로 채운다 (options 가 이긴다).
 * 네이티브(JSB)에 crypto.getRandomValues 가 없으면 게스트 로그인 전에 options.randomBytes 를 넣어야 한다 (README 참고).
 */
export function createCocosNeoClient(
  options: NeoClientOptions & { randomBytes?: RandomBytes },
): NeoClient {
  return new NeoClient({
    language: sys.languageCode,
    deviceName: cocosDeviceName(),
    tokenStore: cocosTokenStore(),
    deviceCredentialStore: cocosDeviceCredentialStore(),
    ...options,
  });
}
