import type { TokenResponse, UserDto } from "./account";

/** 저장하는 세션 (토큰 원문 — 저장소의 보안 수준을 README 에 적는다). */
export interface StoredTokens {
  accessToken: string;
  /** 액세스 토큰 만료 (UTC 밀리초). */
  accessExpiresAt: number;
  refreshToken?: string | null;
  refreshExpiresAt?: number | null;
  user?: UserDto | null;
}

export function storedTokensFrom(response: TokenResponse): StoredTokens {
  return {
    accessToken: response.accessToken,
    accessExpiresAt: parseUtc(response.expiresAtUtc),
    refreshToken: response.refreshToken ?? null,
    refreshExpiresAt: response.refreshExpiresAtUtc ? parseUtc(response.refreshExpiresAtUtc) : null,
    user: response.user,
  };
}

/** 서버 DateTime 은 시간대 표시가 없을 수 있다 — UTC 로 읽는다. */
export function parseUtc(value: string): number {
  const hasZone = /[zZ]$|[+-]\d\d:?\d\d$/.test(value);
  return Date.parse(hasZone ? value : `${value}Z`);
}

/** 토큰 저장소. 동기 · 비동기 모두 된다. */
export interface TokenStore {
  load(): StoredTokens | null | undefined | Promise<StoredTokens | null | undefined>;
  save(tokens: StoredTokens): void | Promise<void>;
  clear(): void | Promise<void>;
}

/** 기본: 메모리 (앱을 끄면 로그아웃). */
export class MemoryTokenStore implements TokenStore {
  private tokens: StoredTokens | null = null;
  load() {
    return this.tokens;
  }
  save(tokens: StoredTokens) {
    this.tokens = tokens;
  }
  clear() {
    this.tokens = null;
  }
}

/** localStorage 와 같은 모양 (브라우저 localStorage, Cocos `sys.localStorage`). */
export interface StorageLike {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
  removeItem(key: string): void;
}

/** 문자열 저장소에 JSON 으로 둔다. 깨진 값은 없는 것으로 본다. */
abstract class JsonStorage<T> {
  constructor(
    private readonly storage: StorageLike,
    private readonly key: string,
  ) {}
  load(): T | null {
    const json = this.storage.getItem(this.key);
    if (!json) return null;
    try {
      return this.validate(JSON.parse(json));
    } catch {
      return null;
    }
  }
  save(value: T) {
    this.storage.setItem(this.key, JSON.stringify(value));
  }
  clear() {
    this.storage.removeItem(this.key);
  }
  protected abstract validate(value: unknown): T | null;
}

/** localStorage(또는 같은 모양)에 토큰을 둔다. **암호화하지 않는다** — 같은 출처의 스크립트(XSS)가 읽을 수 있다. */
export class StorageTokenStore extends JsonStorage<StoredTokens> implements TokenStore {
  constructor(storage: StorageLike = globalThis.localStorage, key = "neo.tokens") {
    super(storage, key);
  }
  protected validate(value: unknown): StoredTokens | null {
    const tokens = value as StoredTokens | null;
    return tokens && typeof tokens.accessToken === "string" && tokens.accessToken ? tokens : null;
  }
}

/** 게스트(기기) 로그인 자격 증명 — 기기 ID + 비밀값. 로그아웃해도 남아야 한다 (토큰 저장소와 따로). */
export interface DeviceCredential {
  deviceId: string;
  deviceSecret: string;
}

export interface DeviceCredentialStore {
  load(): DeviceCredential | null | undefined | Promise<DeviceCredential | null | undefined>;
  save(credential: DeviceCredential): void | Promise<void>;
  clear(): void | Promise<void>;
}

export class MemoryDeviceCredentialStore implements DeviceCredentialStore {
  private credential: DeviceCredential | null = null;
  load() {
    return this.credential;
  }
  save(credential: DeviceCredential) {
    this.credential = credential;
  }
  clear() {
    this.credential = null;
  }
}

/** localStorage(또는 같은 모양)에 기기 자격 증명을 둔다. 브라우저 저장소를 지우면 게스트 계정을 잃는다 — 승격을 권한다. */
export class StorageDeviceCredentialStore
  extends JsonStorage<DeviceCredential>
  implements DeviceCredentialStore
{
  constructor(storage: StorageLike = globalThis.localStorage, key = "neo.device") {
    super(storage, key);
  }
  protected validate(value: unknown): DeviceCredential | null {
    const credential = value as DeviceCredential | null;
    return credential &&
      typeof credential.deviceId === "string" &&
      typeof credential.deviceSecret === "string"
      ? credential
      : null;
  }
}

/** 난수 바이트. 기본은 crypto.getRandomValues — 없는 런타임(일부 Cocos 네이티브)은 NeoClientOptions.randomBytes 로 넣는다. */
export type RandomBytes = (length: number) => Uint8Array;

export function defaultRandomBytes(length: number): Uint8Array {
  const bytes = new Uint8Array(length);
  if (typeof globalThis.crypto?.getRandomValues === "function") {
    globalThis.crypto.getRandomValues(bytes);
    return bytes;
  }
  throw new Error(
    "crypto.getRandomValues 가 없는 런타임입니다. NeoClientOptions.randomBytes 에 안전한 난수 함수를 넣으세요 (게스트 비밀값).",
  );
}

/** 새 기기 자격 증명: 기기 ID 는 16바이트 hex(32자), 비밀값은 32바이트 base64url(43자) — C# DeviceCredential.Create 와 같은 길이. */
export function createDeviceCredential(
  randomBytes: RandomBytes = defaultRandomBytes,
): DeviceCredential {
  const id = Array.from(randomBytes(16), (b) => b.toString(16).padStart(2, "0")).join("");
  return { deviceId: id, deviceSecret: base64Url(randomBytes(32)) };
}

const alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";

function base64Url(bytes: Uint8Array): string {
  let out = "";
  for (let i = 0; i < bytes.length; i += 3) {
    const n = ((bytes[i] ?? 0) << 16) | ((bytes[i + 1] ?? 0) << 8) | (bytes[i + 2] ?? 0);
    const chars = i + 2 < bytes.length ? 4 : i + 1 < bytes.length ? 3 : 2;
    for (let c = 0; c < chars; c++) out += alphabet[(n >> (18 - c * 6)) & 63];
  }
  return out;
}
