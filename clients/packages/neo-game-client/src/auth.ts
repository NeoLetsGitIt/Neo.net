import {
  AccountRoutes,
  type ExternalProviderDto,
  type ExternalTokenProvider,
  type RegisterRequest,
  type TokenResponse,
  type UserDto,
} from "./account";
import type { NeoClient } from "./client";
import { ApiError, ApiErrorCodes, ApiResult } from "./errors";
import {
  createDeviceCredential,
  type DeviceCredentialStore,
  defaultRandomBytes,
  type RandomBytes,
  type StoredTokens,
  storedTokensFrom,
  type TokenStore,
} from "./stores";
import { clientText } from "./text";

/** 웹 소셜 로그인을 시작할 때 만드는 임의 값 — 돌아온 토큰이 내가 시작한 로그인의 것인지 확인한다. sessionStorage 에 둔다. */
export const newLoginState = (randomBytes: RandomBytes = defaultRandomBytes): string =>
  Array.from(randomBytes(16), (b) => b.toString(16).padStart(2, "0")).join("");

/** 세션이 끝난 이유. */
export type SessionEndReason = "signedOut" | "expired";

type Outcome =
  | { kind: "renewed"; accessToken: string }
  | { kind: "networkError" }
  | { kind: "ended" };

const anonymous = { anonymous: true } as const;

/**
 * 회원 세션 (JWT 액세스 토큰 + 리프레시 토큰). neo.auth 로 쓴다 — C# NeoAuthSession 과 같은 규칙:
 * - 로그인하면 토큰을 TokenStore 에 저장하고, 다음 실행에서 restore() 로 이어간다
 * - 액세스 토큰이 만료에 가까우면 요청 전에, 서버가 401 이면 요청 후에 리프레시한다 — 동시 요청도 갱신은 한 번(single-flight)
 * - 리프레시가 거부되면(만료 · 폐기 · 재사용 감지) 토큰을 지우고 sessionEnded("expired") — 로그인 화면으로.
 *   네트워크 오류로 갱신하지 못하면 세션은 유지한다 (오프라인)
 */
export class NeoAuthSession {
  private tokens: StoredTokens | null = null;
  private loaded: Promise<void> | null = null;
  private refreshing: Promise<Outcome> | null = null;
  // 핸들러 Set 은 Array.from 으로 복사한다: Babel loose 변환(Cocos Creator 3.8 스크립트 빌드)은 [...set] 을 [].concat(set) 으로 바꿔 Set 자체를 원소로 만든다
  private readonly signedInHandlers = new Set<(user: UserDto) => void>();
  private readonly endedHandlers = new Set<(reason: SessionEndReason) => void>();
  /** 지금까지 서버에 리프레시를 요청한 횟수 (진단 · 테스트용). */
  refreshCount = 0;

  constructor(
    private readonly client: NeoClient,
    private readonly store: TokenStore,
    private readonly devices: DeviceCredentialStore,
  ) {}

  /** 로그인했거나 복원한 사용자 (토큰 발급 시점의 정보 — 최신은 me()). */
  get user(): UserDto | undefined {
    return this.tokens?.user ?? undefined;
  }

  get isSignedIn(): boolean {
    return this.tokens !== null;
  }

  /** 로그인 성공. 해제 함수를 돌려준다. */
  onSignedIn(handler: (user: UserDto) => void): () => void {
    this.signedInHandlers.add(handler);
    return () => this.signedInHandlers.delete(handler);
  }

  /** 세션이 끝났다 — 로그아웃("signedOut") 또는 갱신 거부("expired"). 해제 함수를 돌려준다. */
  onSessionEnded(handler: (reason: SessionEndReason) => void): () => void {
    this.endedHandlers.add(handler);
    return () => this.endedHandlers.delete(handler);
  }

  /** 저장소의 토큰으로 세션을 이어간다. 액세스 토큰이 만료됐으면 갱신을 시도한다. 로그인 상태면 true. */
  async restore(): Promise<boolean> {
    await this.ensureLoaded();
    if (!this.tokens) return false;
    await this.getAccessToken();
    return this.isSignedIn;
  }

  /** 지난 세션을 잇고, 없으면 게스트로 들어간다 — 로그인 화면 없이 시작하는 게임 · 앱용. */
  async restoreOrGuest(): Promise<ApiResult> {
    if (await this.restore()) return ApiResult.success(undefined, 200);
    const guest = await this.loginAsGuest();
    return guest.isSuccess ? ApiResult.success(undefined, guest.status) : guest;
  }

  /** 이메일 · 비밀번호 로그인. 2단계 인증 계정은 "account.two_factor_required" 가 오면 코드를 받아 다시 부른다. */
  async login(
    email: string,
    password: string,
    options: { twoFactorCode?: string; recoveryCode?: string } = {},
  ): Promise<ApiResult<TokenResponse>> {
    const result = await this.client.post<TokenResponse>(
      AccountRoutes.token,
      { email, password, ...options, deviceName: this.client.options.deviceName },
      anonymous,
    );
    if (result.isSuccess) await this.signIn(result.value);
    return result;
  }

  /**
   * 게스트(기기) 로그인. 기기 자격 증명이 없으면 만들어 **먼저 저장한 뒤** 보낸다 (응답을 잃어도 같은 계정으로 다시 들어온다).
   * 서버가 게스트를 끄면 404(account.guest_disabled), 이 기기가 이미 승격됐으면 409(account.guest_upgraded — 자격 증명을 지운다).
   * `displayName` 은 이 기기로 **처음 가입할 때만** 쓰인다 (이미 있는 게스트면 무시 — 바꾸려면 {@link changeDisplayName}).
   * 이름이 서버 규칙(Neo:Identity:DisplayName)에 맞지 않으면 400 (`fieldErrors.DisplayName`).
   */
  async loginAsGuest(displayName?: string): Promise<ApiResult<TokenResponse>> {
    let credential = await this.devices.load();
    if (!credential) {
      credential = createDeviceCredential(this.client.randomBytes);
      await this.devices.save(credential);
    }
    const result = await this.client.post<TokenResponse>(
      AccountRoutes.guest,
      { ...credential, deviceName: this.client.options.deviceName, displayName },
      anonymous,
    );
    if (result.isSuccess) await this.signIn(result.value);
    else if (result.error.code === ApiErrorCodes.guestUpgraded) await this.devices.clear();
    return result;
  }

  /**
   * 로그인한 게스트를 이메일 · 비밀번호 계정으로 승격한다 (같은 사용자 ID — 진행 데이터 유지). 새 토큰으로 바꾸고 기기 자격 증명을 지운다.
   * 서버가 이메일 인증을 요구하면 403(account.email_not_confirmed) — 승격은 됐고 세션은 끝난다. 인증 후 이메일로 로그인한다.
   */
  async upgradeGuest(
    email: string,
    password: string,
    displayName?: string,
  ): Promise<ApiResult<TokenResponse>> {
    await this.ensureLoaded();
    if (!this.tokens) return this.notSignedIn();
    const result = await this.client.post<TokenResponse>(AccountRoutes.guestUpgrade, {
      email,
      password,
      displayName,
      deviceName: this.client.options.deviceName,
    });
    if (result.isSuccess) {
      await this.devices.clear();
      await this.signIn(result.value);
    } else if (result.error.code === ApiErrorCodes.emailNotConfirmed) {
      await this.devices.clear();
      await this.end("signedOut");
    }
    return result;
  }

  /**
   * 네이티브 로그인(Sign in with Apple · Google Sign-In)의 ID 토큰으로 로그인 (처음이면 가입).
   * nonce 는 로그인 요청에 넣은 원문. 2단계 인증 계정이면 "account.two_factor_required" — 코드를 받아 다시 부른다.
   */
  async loginWithIdToken(
    provider: ExternalTokenProvider,
    idToken: string,
    options: {
      nonce?: string;
      displayName?: string;
      twoFactorCode?: string;
      recoveryCode?: string;
    } = {},
  ): Promise<ApiResult<TokenResponse>> {
    const result = await this.client.post<TokenResponse>(
      AccountRoutes.externalToken,
      { provider, idToken, ...options, deviceName: this.client.options.deviceName },
      anonymous,
    );
    if (result.isSuccess) await this.signIn(result.value);
    return result;
  }

  /** 로그인한 계정에 Apple · Google 로그인을 연결한다. 게스트면 승격된다 (새 토큰으로 바꾸고 기기 자격 증명을 지운다). */
  async linkIdToken(
    provider: ExternalTokenProvider,
    idToken: string,
    options: { nonce?: string } = {},
  ): Promise<ApiResult<TokenResponse>> {
    await this.ensureLoaded();
    if (!this.tokens) return this.notSignedIn();
    const result = await this.client.post<TokenResponse>(AccountRoutes.externalTokenLink, {
      provider,
      idToken,
      ...options,
      deviceName: this.client.options.deviceName,
    });
    if (result.isSuccess) {
      if (!result.value.user.isGuest) await this.devices.clear();
      await this.signIn(result.value);
    }
    return result;
  }

  /** 서버에 키가 설정된 웹 소셜 로그인 제공자 (Google · KakaoTalk · Naver). */
  externalProviders(): Promise<ApiResult<ExternalProviderDto[]>> {
    return this.client.get<ExternalProviderDto[]>(AccountRoutes.externalProviders, anonymous);
  }

  /**
   * 웹 화면의 소셜 로그인을 시작한다 → 브라우저를 보낼 주소. 끝나면 `returnUrl#access_token=…` 로 돌아오고 {@link finishWebLogin} 으로 마친다.
   * 로그인한 상태면 그 계정에 연결한다 — 게스트는 진행 데이터를 지닌 채 승격되고, 그 소셜 계정을 이미 쓰고 있었으면 그 계정으로 바뀐다.
   * `returnUrl` 은 서버 설정 Neo:Identity:MobileRedirectUris 에 있어야 한다 (이 서버가 내준 화면이면 "/app/" 같은 경로).
   */
  async startWebLogin(
    provider: string,
    returnUrl: string,
    state: string,
  ): Promise<ApiResult<string>> {
    await this.ensureLoaded();
    if (this.tokens) {
      const result = await this.client.post<{ url: string }>(
        AccountRoutes.externalLoginLink(provider),
        { returnUrl, state },
        // 응답이 심는 상관 쿠키가 브라우저에 남아야 제공자에게서 돌아왔을 때 서버가 받아 준다
        { cookies: true },
      );
      return result.isSuccess ? ApiResult.success(result.value.url, result.status) : result;
    }
    const query = `redirectUri=${encodeURIComponent(returnUrl)}&state=${encodeURIComponent(state)}`;
    return ApiResult.success(
      this.client.url(`${AccountRoutes.mobileLogin(provider)}?${query}`),
      200,
    );
  }

  /**
   * 앱의 소셜 로그인을 시작한다 → 폰의 브라우저(Custom Tab · SFSafariViewController)로 열 주소. 구글은 앱 안의 웹 화면에서 로그인을 막는다.
   * 끝나면 앱 주소 `returnUrl#…` 로 돌아오고 {@link finishWebLogin} 으로 마친다. 로그인한 상태의 연결 · 승격은 {@link startWebLogin} 과 같다.
   * 브라우저는 앱의 로그인을 모르므로 서버는 표만 돌려주고, 연결은 마칠 때 앱의 토큰으로 한다.
   */
  async startAppLogin(provider: string, returnUrl: string, state: string): Promise<string> {
    await this.ensureLoaded();
    const query = `redirectUri=${encodeURIComponent(returnUrl)}&state=${encodeURIComponent(state)}`;
    return this.client.url(
      `${AccountRoutes.mobileLogin(provider)}?${query}${this.tokens ? "&link=true" : ""}`,
    );
  }

  /**
   * 소셜 로그인에서 돌아온 주소의 조각(#…)으로 로그인을 마친다. 소셜 로그인의 조각이 아니면 null.
   * `state` 는 시작할 때 만든 값 — 다르면 거절한다 (남이 자기 토큰을 붙여 만든 주소로 그 계정에 로그인되는 것을 막는다).
   */
  async finishWebLogin(hash: string, state: string | null): Promise<ApiResult<UserDto> | null> {
    const fragment = new Map<string, string>();
    for (const part of hash.replace(/^#/, "").split("&")) {
      const at = part.indexOf("=");
      if (at > 0) fragment.set(part.slice(0, at), decode(part.slice(at + 1)));
    }
    const accessToken = fragment.get("access_token");
    const ticket = fragment.get("link_ticket");
    const code = fragment.get("error");
    if (!accessToken && !ticket && !code) return null;

    if (ticket && state && fragment.get("state") === state) {
      await this.ensureLoaded();
      if (!this.tokens) return this.notSignedIn();
      const result = await this.client.post<TokenResponse>(AccountRoutes.externalLinkTicket, {
        ticket,
        deviceName: this.client.options.deviceName,
      });
      if (!result.isSuccess) return result;
      await this.devices.clear();
      await this.signIn(result.value);
      return ApiResult.success(result.value.user, result.status);
    }

    if (!state || fragment.get("state") !== state || !accessToken) {
      const message = code && fragment.get("state") === state && fragment.get("error_description");
      return ApiResult.failure(
        new ApiError(
          (message && code) || "invalid_state",
          message || clientText.loginExpired(this.client.language),
          401,
        ),
      );
    }

    const user: UserDto = {
      id: fragment.get("user_id") ?? "",
      email: fragment.get("email") ?? "",
      displayName: fragment.get("name") ?? null,
      roles: [],
      isGuest: false,
    };
    const utc = (seconds: string | undefined) =>
      seconds ? new Date(Number(seconds) * 1000).toISOString() : null;
    await this.devices.clear();
    await this.signIn({
      accessToken,
      expiresAtUtc: utc(fragment.get("expires_at")) ?? new Date(this.client.now()).toISOString(),
      refreshToken: fragment.get("refresh_token") ?? null,
      refreshExpiresAtUtc: utc(fragment.get("refresh_expires_at")),
      user,
    });
    return ApiResult.success(user, 200);
  }

  /** 가입 (로그인하지 않는다 — 이어서 login). */
  register(request: RegisterRequest): Promise<ApiResult<UserDto>> {
    return this.client.post<UserDto>(AccountRoutes.register, request, anonymous);
  }

  /** 내 정보 (서버의 최신 값). 저장된 사용자 정보도 바꾼다. */
  async me(): Promise<ApiResult<UserDto>> {
    await this.ensureLoaded();
    if (!this.tokens) return this.notSignedIn();
    const result = await this.client.get<UserDto>(AccountRoutes.me);
    if (result.isSuccess && this.tokens) {
      this.tokens = { ...this.tokens, user: result.value };
      await this.store.save(this.tokens);
    }
    return result;
  }

  /**
   * 표시 이름 바꾸기 (게스트도 된다). 성공하면 저장된 사용자 정보도 바꾼다.
   * 400 규칙 · 필터 위반, 409 `account.display_name_taken`(고유성을 켠 서버) · `account.display_name_cooldown`.
   */
  async changeDisplayName(displayName: string): Promise<ApiResult<UserDto>> {
    await this.ensureLoaded();
    if (!this.tokens) return this.notSignedIn();
    const result = await this.client.put<UserDto>(AccountRoutes.displayName, { displayName });
    if (result.isSuccess && this.tokens) {
      this.tokens = { ...this.tokens, user: result.value };
      await this.store.save(this.tokens);
    }
    return result;
  }

  /** 로그아웃: 서버의 리프레시 토큰을 폐기(이 기기)하고 저장소를 비운다. 서버에 닿지 못해도 이 기기에서는 로그아웃된다. */
  async logout(): Promise<void> {
    await this.ensureLoaded();
    const refreshToken = this.tokens?.refreshToken;
    if (refreshToken)
      await this.client.post(AccountRoutes.tokenRevoke, { refreshToken }, anonymous);
    await this.end("signedOut");
  }

  /** 요청에 붙일 액세스 토큰. 만료가 가까우면 먼저 갱신한다. 로그인하지 않았거나 세션이 끝났으면 null. 실시간 연결도 이것을 쓴다. */
  async getAccessToken(): Promise<string | null> {
    await this.ensureLoaded();
    const tokens = this.tokens;
    if (!tokens) return null;
    if (
      tokens.accessExpiresAt - this.client.now() > this.client.options.refreshBeforeExpiryMs ||
      !tokens.refreshToken
    ) {
      return tokens.accessToken;
    }
    const outcome = await this.refresh(tokens.accessToken);
    if (outcome.kind === "renewed") return outcome.accessToken;
    return outcome.kind === "networkError" ? tokens.accessToken : null;
  }

  /** 401 을 받은 뒤: 그사이 다른 요청이 이미 갱신했으면 새 토큰, 아니면 한 번 갱신해서 돌려준다. 갱신할 수 없으면 null. */
  async renewAfterUnauthorized(rejectedToken: string): Promise<string | null> {
    const tokens = this.tokens;
    if (!tokens) return null;
    if (tokens.accessToken !== rejectedToken) return tokens.accessToken;
    if (!tokens.refreshToken) {
      await this.end("expired");
      return null;
    }
    const outcome = await this.refresh(rejectedToken);
    return outcome.kind === "renewed" ? outcome.accessToken : null;
  }

  /** 같은 토큰을 바탕으로 한 갱신은 하나만 돌린다 — 동시에 부른 쪽은 같은 Promise 를 기다린다. */
  private refresh(basedOnAccessToken: string): Promise<Outcome> {
    if (this.refreshing) return this.refreshing;
    if (!this.tokens) return Promise.resolve({ kind: "ended" });
    if (this.tokens.accessToken !== basedOnAccessToken) {
      return Promise.resolve({ kind: "renewed", accessToken: this.tokens.accessToken });
    }
    this.refreshing = this.refreshCore().finally(() => {
      this.refreshing = null;
    });
    return this.refreshing;
  }

  private async refreshCore(): Promise<Outcome> {
    const refreshToken = this.tokens?.refreshToken;
    if (!refreshToken) return { kind: "ended" };
    this.refreshCount++;
    const result = await this.client.post<TokenResponse>(
      AccountRoutes.tokenRefresh,
      { refreshToken },
      anonymous,
    );
    if (result.isSuccess) {
      this.tokens = storedTokensFrom(result.value);
      await this.store.save(this.tokens);
      return { kind: "renewed", accessToken: this.tokens.accessToken };
    }
    // 서버가 잠깐 아프거나 다시 켜지는 중(5xx)이면 연결이 안 된 것과 같다 — 거절당한 것이 아니다
    if (result.error.isNetworkError || result.error.status >= 500) return { kind: "networkError" };
    // 제재 · 업데이트 필요 · 요청 과다: 토큰이 무효가 된 것은 아니다 — 세션을 지우지 않는다 (제재가 끝나면 그대로 이어 쓴다)
    if (result.error.isSanctioned || result.error.isUpdateRequired || result.error.isRateLimited)
      return { kind: "networkError" };
    await this.end("expired");
    return { kind: "ended" };
  }

  private async signIn(response: TokenResponse): Promise<void> {
    this.tokens = storedTokensFrom(response);
    this.loaded = Promise.resolve();
    await this.store.save(this.tokens);
    for (const handler of Array.from(this.signedInHandlers)) handler(response.user);
  }

  private async end(reason: SessionEndReason): Promise<void> {
    const hadSession = this.tokens !== null;
    this.tokens = null;
    this.loaded = Promise.resolve();
    await this.store.clear();
    if (hadSession || reason === "signedOut")
      for (const handler of Array.from(this.endedHandlers)) handler(reason);
  }

  private ensureLoaded(): Promise<void> {
    this.loaded ??= (async () => {
      const tokens = await this.store.load();
      this.tokens = tokens?.accessToken ? tokens : null;
    })().catch((error: unknown) => {
      this.loaded = null; // 저장소 오류 — 다음 호출에서 다시 읽는다
      throw error;
    });
    return this.loaded;
  }

  private notSignedIn<T>(): ApiResult<T> {
    return ApiResult.failure(
      new ApiError(ApiErrorCodes.notSignedIn, clientText.notSignedIn(this.client.language), 0),
    );
  }
}

/** 서버가 Uri.EscapeDataString 으로 넣은 값. 깨진 값은 그대로 둔다. */
function decode(value: string): string {
  try {
    return decodeURIComponent(value);
  } catch {
    return value;
  }
}
