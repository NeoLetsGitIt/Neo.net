import { expect, it, vi } from "vitest";
import {
  createWebLogin,
  fetchTransport,
  MemoryDeviceCredentialStore,
  MemoryTokenStore,
  NeoClient,
  newLoginState,
} from "./index";

const clock = Date.parse("2026-12-01T00:00:00Z");
const later = Math.floor(clock / 1000) + 3600;

function client(reply: (url: string) => unknown = () => ({})) {
  const requests: { url: string; body: unknown; authorization?: string }[] = [];
  const devices = new MemoryDeviceCredentialStore();
  const tokens = new MemoryTokenStore();
  const neo = new NeoClient({
    baseUrl: "https://api.test",
    language: "ko",
    now: () => clock,
    tokenStore: tokens,
    deviceCredentialStore: devices,
    transport: async (request) => {
      requests.push({
        url: request.url,
        body: JSON.parse(request.body ?? "null"),
        authorization: request.headers.Authorization,
      });
      return { status: 200, header: () => null, body: JSON.stringify(reply(request.url)) };
    },
  });
  return { neo, requests, devices, tokens };
}

it("signed out: goes straight to the provider start address", async () => {
  const { neo, requests } = client();
  const result = await neo.auth.startWebLogin("KakaoTalk", "/app/", "s1");
  expect(result.isSuccess && result.value).toBe(
    "https://api.test/account/mobile-login/KakaoTalk?redirectUri=%2Fapp%2F&state=s1",
  );
  expect(requests).toEqual([]);
});

it("guest: links the current account, then becomes a member on this device", async () => {
  const { neo, requests, devices, tokens } = client((url) =>
    url.endsWith("/guest")
      ? {
          accessToken: "guest",
          expiresAtUtc: "2026-12-01T01:00:00",
          user: { id: "u1", email: "", roles: [], isGuest: true },
        }
      : { url: "https://provider.test/login" },
  );
  await neo.auth.loginAsGuest();
  expect(devices.load()).not.toBeNull();

  const started = await neo.auth.startWebLogin("Google", "/app/", "s1");
  expect(started.isSuccess && started.value).toBe("https://provider.test/login");
  expect(requests[1]).toEqual({
    url: "https://api.test/api/account/external-login/Google/link",
    body: { returnUrl: "/app/", state: "s1" },
    authorization: "Bearer guest",
  });

  const done = await neo.auth.finishWebLogin(
    `#access_token=a%2Bb&expires_at=${later}&user_id=u1&email=&name=${encodeURIComponent("홍 길동")}&refresh_token=r&refresh_expires_at=${later + 60}&state=s1`,
    "s1",
  );
  expect(done?.isSuccess).toBe(true);
  expect(devices.load()).toBeNull();
  expect(tokens.load()).toMatchObject({
    accessToken: "a+b",
    accessExpiresAt: later * 1000,
    refreshToken: "r",
    user: { id: "u1", displayName: "홍 길동", isGuest: false },
  });
});

it("keeps the correlation cookie of the link response, and no other cookies", async () => {
  const sent: [string, RequestCredentials | undefined][] = [];
  const neo = new NeoClient({
    baseUrl: "https://api.test",
    now: () => clock,
    transport: fetchTransport(async (url, init) => {
      sent.push([new URL(String(url)).pathname, init?.credentials]);
      return Response.json({
        accessToken: "guest",
        expiresAtUtc: "2026-12-01T01:00:00",
        user: { id: "u1", email: "", roles: [], isGuest: true },
        url: "https://provider.test/login",
      });
    }),
  });
  await neo.auth.loginAsGuest();
  await neo.auth.startWebLogin("Google", "/app/", "s1");
  expect(sent).toEqual([
    ["/api/account/guest", "omit"],
    ["/api/account/external-login/Google/link", "same-origin"],
  ]);
});

it("guest in an app: the phone's browser brings a ticket, and the app links it with its own token", async () => {
  const member = {
    accessToken: "member",
    expiresAtUtc: "2026-12-01T01:00:00",
    refreshToken: "r",
    user: { id: "u1", email: "", roles: [], isGuest: false },
  };
  const { neo, requests, devices, tokens } = client((url) =>
    url.endsWith("/guest")
      ? { ...member, accessToken: "guest", user: { ...member.user, isGuest: true } }
      : member,
  );
  const start = () => neo.auth.startAppLogin("Naver", "neo-test://auth", "s1");
  const address =
    "https://api.test/account/mobile-login/Naver?redirectUri=neo-test%3A%2F%2Fauth&state=s1";
  expect(await start()).toBe(address);
  await neo.auth.loginAsGuest();
  expect(await start()).toBe(`${address}&link=true`);

  // 이 앱이 시작하지 않은 표는 서버에 보내지도 않는다
  const planted = await neo.auth.finishWebLogin("#link_ticket=t&state=other", "s1");
  expect(planted?.isSuccess).toBe(false);
  expect(requests).toHaveLength(1);

  const done = await neo.auth.finishWebLogin("#link_ticket=a%2Bb&state=s1", "s1");
  expect(done?.isSuccess).toBe(true);
  expect(requests[1]).toMatchObject({
    url: "https://api.test/api/account/external-login/link-ticket",
    body: { ticket: "a+b" },
    authorization: "Bearer guest",
  });
  expect(devices.load()).toBeNull();
  expect(tokens.load()).toMatchObject({ accessToken: "member", user: { isGuest: false } });
});

it("ignores other fragments and refuses tokens this screen did not ask for", async () => {
  const { neo, tokens } = client();
  expect(await neo.auth.finishWebLogin("", null)).toBeNull();
  expect(await neo.auth.finishWebLogin("#section", "s1")).toBeNull();

  const planted = `#access_token=evil&expires_at=${later}&user_id=x`;
  for (const [hash, state] of [
    [planted, null],
    [`${planted}&state=other`, "s1"],
    ["#error=x&error_description=%ED%94%BC%EC%8B%B1", "s1"],
  ] as const) {
    const result = await neo.auth.finishWebLogin(hash, state);
    expect(result?.isSuccess).toBe(false);
    if (result && !result.isSuccess) expect(result.error.code).toBe("invalid_state");
  }
  expect(tokens.load()).toBeNull();
});

it("reports the server's reason when the state matches", async () => {
  const { neo } = client();
  const result = await neo.auth.finishWebLogin(
    `#error=account.external_cancelled&error_description=${encodeURIComponent("취소됨")}&state=s1`,
    "s1",
  );
  if (!result || result.isSuccess) throw new Error("실패여야 한다");
  expect([result.error.code, result.error.message]).toEqual([
    "account.external_cancelled",
    "취소됨",
  ]);
});

it("makes a new state every time", () => {
  expect(newLoginState()).toMatch(/^[0-9a-f]{32}$/);
  expect(newLoginState()).not.toBe(newLoginState());
});

it("createWebLogin: leaves for the provider, then finishes once and cleans the address", async () => {
  const { neo } = client();
  const kept = new Map<string, string>();
  const storage = {
    getItem: (key: string) => kept.get(key) ?? null,
    setItem: (key: string, value: string) => void kept.set(key, value),
    removeItem: (key: string) => void kept.delete(key),
  };
  const location = { hash: "", pathname: "/cook/", search: "?a=1", assign: vi.fn() };
  const history = { replaceState: vi.fn() };
  vi.stubGlobal("window", { location, history });
  try {
    const login = createWebLogin(neo.auth, { stateKey: "k", returnUrl: "/cook/", storage });
    expect(await login.finish()).toBeNull();
    expect((await login.start("Naver")).isSuccess).toBe(true);
    const state = kept.get("k");
    expect(location.assign).toHaveBeenCalledWith(
      `https://api.test/account/mobile-login/Naver?redirectUri=%2Fcook%2F&state=${state}`,
    );
    location.hash = `#access_token=a&expires_at=${later}&user_id=u1&email=&name=&state=${state}`;
    expect((await login.finish())?.isSuccess).toBe(true);
    expect(history.replaceState).toHaveBeenCalledWith(null, "", "/cook/?a=1");
    expect(kept.size).toBe(0);
  } finally {
    vi.unstubAllGlobals();
  }
});

it("restoreOrGuest: a new device becomes a guest, a known one just continues", async () => {
  const { neo, requests } = client(() => ({
    accessToken: "guest",
    expiresAtUtc: "2026-12-01T01:00:00",
    user: { id: "u1", email: "", roles: [], isGuest: true },
  }));
  expect((await neo.auth.restoreOrGuest()).isSuccess).toBe(true);
  expect((await neo.auth.restoreOrGuest()).isSuccess).toBe(true);
  expect(requests).toHaveLength(1);
});
