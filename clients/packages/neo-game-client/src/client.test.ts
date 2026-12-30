import { describe, expect, it } from "vitest";
import {
  ApiException,
  createNeoMutator,
  MemoryDeviceCredentialStore,
  MemoryTokenStore,
  NeoClient,
  NeoQuery,
  type NeoTransport,
  StorageDeviceCredentialStore,
  StorageTokenStore,
  type TransportRequest,
  TransportTimeoutError,
} from "./index";

type Handler = (
  request: TransportRequest,
) => { status: number; body?: unknown; headers?: Record<string, string> } | Promise<never>;

/** 가짜 서버: 경로별 처리기, 보낸 요청 기록. */
function fakeServer(handler: Handler) {
  const requests: TransportRequest[] = [];
  const transport: NeoTransport = async (request) => {
    requests.push(request);
    await Promise.resolve();
    const reply = await handler(request);
    const headers = Object.fromEntries(
      Object.entries(reply.headers ?? {}).map(([k, v]) => [k.toLowerCase(), v]),
    );
    return {
      status: reply.status,
      header: (name) => headers[name.toLowerCase()] ?? null,
      body:
        reply.body === undefined
          ? ""
          : typeof reply.body === "string"
            ? reply.body
            : JSON.stringify(reply.body),
    };
  };
  return { transport, requests };
}

const path = (r: TransportRequest) => new URL(r.url).pathname;
const bodyOf = (r?: TransportRequest): unknown => JSON.parse(r?.body ?? "null");
const user = { id: "u1", email: "a@neo.test", roles: [] };
const clock = Date.parse("2026-12-01T00:00:00Z");
const token = (name: string, minutes = 60) => ({
  accessToken: name,
  expiresAtUtc: new Date(clock + minutes * 60_000).toISOString().replace("Z", ""), // 서버 DateTime 처럼 시간대 없이도 UTC 로 읽는다
  refreshToken: `refresh-${name}`,
  user,
});

function client(handler: Handler, extra: Partial<ConstructorParameters<typeof NeoClient>[0]> = {}) {
  const server = fakeServer(handler);
  const neo = new NeoClient({
    baseUrl: "https://api.test/",
    language: "en",
    clientVersion: "1.0 (test)",
    transport: server.transport,
    now: () => clock,
    ...extra,
  });
  return { neo, ...server };
}

describe("NeoClient", () => {
  it("maps ProblemDetails to ApiError with field errors and trace id", async () => {
    const { neo, requests } = client(() => ({
      status: 400,
      body: {
        title: "검증",
        detail: "Title is required.",
        code: "validation",
        traceId: "t-1",
        errors: { Title: ["Title is required."] },
      },
    }));
    const result = await neo.post<{ id: number }>("api/notes", { title: "" });

    expect(result.isFailure).toBe(true);
    expect(result.error?.code).toBe("validation");
    expect(result.error?.field("title")).toBe("Title is required.");
    expect(result.error?.traceId).toBe("t-1");
    expect(requests[0]?.headers["Accept-Language"]).toBe("en");
    expect(requests[0]?.headers["X-Neo-Client-Version"]).toBe("1.0 (test)");
    expect(requests[0]?.url).toBe("https://api.test/api/notes");
  });

  it("returns network_error and timeout as results, and rethrows caller aborts", async () => {
    const down = client(() => Promise.reject(new TypeError("fetch failed")));
    const offline = await down.neo.get("api/x");
    expect(offline.error?.code).toBe("network_error");
    expect(offline.error?.isNetworkError).toBe(true);

    const slow = client(() => Promise.reject(new TransportTimeoutError()));
    expect((await slow.neo.get("api/x")).error?.code).toBe("timeout");

    const controller = new AbortController();
    controller.abort();
    const aborted = client(() => {
      const error = new Error("aborted");
      error.name = "AbortError";
      return Promise.reject(error);
    });
    await expect(aborted.neo.get("api/x", { signal: controller.signal })).rejects.toThrow(
      "aborted",
    );
  });

  it("maps 429 · 426 · sanction · idempotency problems to typed errors and events", async () => {
    const replies: Record<
      string,
      { status: number; body?: unknown; headers?: Record<string, string> }
    > = {
      "/api/limited": {
        status: 429,
        headers: { "Retry-After": "7" },
        body: { code: "rate_limited", detail: "slow down", retryAfterSeconds: 7 },
      },
      "/api/old": {
        status: 426,
        body: {
          code: "client.update_required",
          detail: "update",
          minimumVersion: "2.0",
          updateUrl: "https://store.test/app",
        },
      },
      "/api/banned": {
        status: 403,
        body: {
          code: "account.sanctioned",
          detail: "banned",
          sanctionReason: "cheating",
          sanctionEndsAtUtc: "2026-12-31T00:00:00Z",
        },
      },
      "/api/busy": {
        status: 409,
        headers: { "Retry-After": "1" },
        body: { code: "idempotency.in_progress" },
      },
      "/api/reused": { status: 422, body: { code: "idempotency.key_reused" } },
      "/api/cheat": {
        status: 400,
        body: { code: "drop.score_mismatch", detail: "no", traceId: "t", score: 120, lines: 3 },
      },
    };
    const { neo } = client((r) => replies[path(r)] ?? { status: 404 });
    const updates: string[] = [];
    const sanctions: string[] = [];
    neo.onUpdateRequired((e) => updates.push(e.details.updateUrl ?? ""));
    const off = neo.onSanctioned((e) => sanctions.push(e.details.sanctionReason ?? ""));

    const limited = (await neo.get("api/limited")).error;
    expect(limited?.isRateLimited).toBe(true);
    expect(limited?.details.retryAfterMs).toBe(7000);

    const old = (await neo.get("api/old")).error;
    expect(old?.isUpdateRequired).toBe(true);
    expect(old?.details.minimumVersion).toBe("2.0");
    expect(updates).toEqual(["https://store.test/app"]);

    const banned = (await neo.get("api/banned")).error;
    expect(banned?.isSanctioned).toBe(true);
    expect(banned?.details.sanctionEndsAtUtc).toBe("2026-12-31T00:00:00Z");
    expect(sanctions).toEqual(["cheating"]);
    off();
    await neo.get("api/banned");
    expect(sanctions).toHaveLength(1);

    expect((await neo.post("api/busy", {})).error?.isIdempotencyInProgress).toBe(true);
    expect((await neo.post("api/reused", {})).error?.isIdempotencyKeyReused).toBe(true);

    // 게임 API 가 덧붙인 확장 값 — 표준 · SDK 가 읽는 멤버는 빠진다
    const cheat = (await neo.post("api/cheat", {})).error;
    expect(cheat?.details.extensions).toEqual({ score: 120, lines: 3 });
    expect(limited?.details.extensions).toBeUndefined();
  });

  it("reads online users and the online count", async () => {
    const { neo, requests } = client((r) => {
      const url = new URL(r.url);
      if (url.pathname === "/api/presence/online/count") return { status: 200, body: { count: 3 } };
      return { status: 200, body: { userIds: ["a", "b"], next: "b" } };
    });

    const page = await neo.presence.getOnlineUsers("a b", 2);
    expect(page.isSuccess && page.value).toEqual({ userIds: ["a", "b"], next: "b" });
    expect(new URL(requests[0]?.url ?? "").search).toBe("?after=a%20b&take=2");
    const count = await neo.presence.getOnlineCount();
    expect(count.isSuccess && count.value.count).toBe(3);
  });

  it("reads the wallet and ledger, and maps insufficient balance to a shortfall", async () => {
    const { neo, requests } = client((r) => {
      const url = new URL(r.url);
      if (url.pathname === "/api/economy/me")
        return {
          status: 200,
          body: {
            ownerId: "u1",
            currencies: [{ kind: "currency", code: "gold", amount: 70 }],
            items: [],
          },
        };
      if (url.pathname === "/api/economy/me/ledger")
        return { status: 200, body: { entries: [], nextBefore: null } };
      return {
        status: 409,
        body: {
          code: "economy.insufficient_balance",
          detail: "Not enough gold",
          assetKind: "currency",
          assetCode: "gold",
          required: 100,
          available: 70,
        },
      };
    });

    const wallet = await neo.economy.getWallet();
    expect(wallet.isSuccess && wallet.value.currencies[0]?.amount).toBe(70);
    await neo.economy.getLedger(42, 10);
    expect(new URL(requests[1]?.url ?? "").search).toBe("?before=42&take=10");

    const buy = await neo.post("api/shop/buy", { item: "sword" });
    expect(buy.isFailure && buy.error.isInsufficientBalance).toBe(true);
    expect(buy.isFailure && buy.error.details.shortfall).toEqual({
      kind: "currency",
      code: "gold",
      required: 100,
      available: 70,
    });
  });

  it("retries 429 after Retry-After only when enabled and within the limit", async () => {
    let calls = 0;
    const waits: number[] = [];
    const handler = () =>
      ++calls === 1
        ? { status: 429, headers: { "Retry-After": "2" }, body: { code: "rate_limited" } }
        : { status: 200, body: { ok: true } };

    const off = client(handler);
    expect((await off.neo.post("api/buy", {}, { idempotencyKey: "k" })).error?.isRateLimited).toBe(
      true,
    );
    expect(off.requests).toHaveLength(1);

    calls = 0;
    const on = client(handler, { rateLimitRetries: 1, delay: async (ms) => void waits.push(ms) });
    const ok = await on.neo.post<{ ok: boolean }>("api/buy", { n: 1 }, { idempotencyKey: "k" });
    expect(ok.isSuccess && ok.value.ok).toBe(true);
    expect(waits).toEqual([2000]);
    expect(on.requests).toHaveLength(2);
    expect(on.requests[1]?.headers["Idempotency-Key"]).toBe("k");
    expect(on.requests[1]?.body).toBe(on.requests[0]?.body);

    calls = 0;
    const tooLong = client(handler, {
      rateLimitRetries: 3,
      maxRateLimitDelayMs: 1000,
      delay: async () => {},
    });
    expect((await tooLong.neo.post("api/buy", {})).error?.isRateLimited).toBe(true);
    expect(tooLong.requests).toHaveLength(1);
  });

  it("sends If-Match and Idempotency-Key, reads ETag version, maps 412", async () => {
    const { neo, requests } = client((r) =>
      r.headers["If-Match"] === '"7"'
        ? { status: 200, body: { id: 1 }, headers: { ETag: '"8"' } }
        : { status: 412 },
    );
    const ok = await neo.put<{ id: number }>(
      "api/notes/1",
      { title: "a" },
      { ifMatch: 7, idempotencyKey: "k-1" },
    );
    expect(ok.isSuccess && ok.version).toBe(8);
    expect(requests[0]?.headers["Idempotency-Key"]).toBe("k-1");

    const stale = await neo.put("api/notes/1", { title: "b" }, { ifMatch: 6 });
    expect(stale.error?.isVersionMismatch).toBe(true);
    expect(stale.error?.code).toBe("version_mismatch");
  });

  it("builds queries like the server expects", () => {
    const query = new NeoQuery()
      .add("q", "a b")
      .add("isDone", false)
      .add("missing", undefined)
      .addEach("difficulty", [1, 2])
      .add("dueTimeFrom", new Date(Date.UTC(2026, 11, 1)));
    expect(query.appendTo("api/quests")).toBe(
      "api/quests?q=a%20b&isDone=false&difficulty=1&difficulty=2&dueTimeFrom=2026-12-01T00%3A00%3A00.000Z",
    );
  });
});

describe("NeoAuthSession", () => {
  it("refreshes once for concurrent 401s and retries every request", async () => {
    let current = "a1";
    const { neo, requests } = client((r) => {
      if (path(r) === "/api/account/token") return { status: 200, body: token("a1") };
      if (path(r) === "/api/account/token/refresh") {
        current = "a2";
        return { status: 200, body: token("a2") };
      }
      return r.headers.Authorization === `Bearer ${current}`
        ? { status: 200, body: { ok: true } }
        : { status: 401 };
    });
    await neo.auth.login("a@neo.test", "pw");
    current = "server-rotated"; // 서버가 a1 을 더 받지 않는다 → 401
    const pending = [neo.get("api/a"), neo.get("api/b"), neo.get("api/c")];
    current = "a2";
    const results = await Promise.all(pending);

    expect(results.every((r) => r.isSuccess)).toBe(true);
    expect(neo.auth.refreshCount).toBe(1);
    expect(requests.filter((r) => path(r) === "/api/account/token/refresh")).toHaveLength(1);
  });

  it("refreshes before expiry (60s) instead of waiting for a 401", async () => {
    const { neo, requests } = client((r) =>
      path(r) === "/api/account/token"
        ? { status: 200, body: token("a1", 0.5) } // 30초 남음
        : path(r) === "/api/account/token/refresh"
          ? { status: 200, body: token("a2") }
          : { status: 200, body: {} },
    );
    await neo.auth.login("a@neo.test", "pw");
    await neo.get("api/x");

    expect(neo.auth.refreshCount).toBe(1);
    expect(requests.at(-1)?.headers.Authorization).toBe("Bearer a2");
  });

  it("ends the session when the refresh token is rejected, keeps it on network errors", async () => {
    let refresh: "reject" | "offline" | "restarting" = "offline";
    const store = new MemoryTokenStore();
    const { neo } = client(
      (r) => {
        if (path(r) === "/api/account/token") return { status: 200, body: token("a1") };
        if (path(r) === "/api/account/token/refresh") {
          if (refresh === "restarting") return { status: 502 };
          return refresh === "offline"
            ? Promise.reject(new TypeError("offline"))
            : { status: 401, body: { code: "account.refresh_invalid", detail: "expired" } };
        }
        return { status: 401 };
      },
      { tokenStore: store },
    );
    const ended: string[] = [];
    neo.auth.onSessionEnded((reason) => ended.push(reason));
    await neo.auth.login("a@neo.test", "pw");

    await neo.get("api/x");
    expect(neo.auth.isSignedIn).toBe(true);
    expect(ended).toEqual([]);

    refresh = "restarting";
    await neo.get("api/x");
    expect(neo.auth.isSignedIn).toBe(true);

    refresh = "reject";
    const result = await neo.get("api/x");
    expect(result.error?.isUnauthorized).toBe(true);
    expect(neo.auth.isSignedIn).toBe(false);
    expect(ended).toEqual(["expired"]);
    expect(store.load()).toBeNull();
  });

  it("keeps the session when refresh is refused for a sanction, and raises onSanctioned", async () => {
    const { neo } = client((r) => {
      if (path(r) === "/api/account/token") return { status: 200, body: token("a1", 0.5) };
      if (path(r) === "/api/account/token/refresh")
        return {
          status: 403,
          body: { code: "account.sanctioned", detail: "banned", sanctionReason: "spam" },
        };
      return { status: 200, body: {} };
    });
    const ended: string[] = [];
    const sanctioned: string[] = [];
    neo.auth.onSessionEnded((reason) => ended.push(reason));
    neo.onSanctioned((e) => sanctioned.push(e.details.sanctionReason ?? ""));
    await neo.auth.login("a@neo.test", "pw");

    await neo.get("api/x");
    expect(sanctioned).toEqual(["spam"]);
    expect(neo.auth.isSignedIn).toBe(true);
    expect(ended).toEqual([]);
  });

  it("restores a saved session and logs out with revoke", async () => {
    const storage = new Map<string, string>();
    const local = {
      getItem: (k: string) => storage.get(k) ?? null,
      setItem: (k: string, v: string) => void storage.set(k, v),
      removeItem: (k: string) => void storage.delete(k),
    };
    const first = client(
      (r) =>
        path(r) === "/api/account/token" ? { status: 200, body: token("a1") } : { status: 204 },
      {
        tokenStore: new StorageTokenStore(local),
      },
    );
    await first.neo.auth.login("a@neo.test", "pw");

    const second = client(() => ({ status: 204 }), { tokenStore: new StorageTokenStore(local) });
    expect(await second.neo.auth.restore()).toBe(true);
    expect(second.neo.auth.user?.email).toBe("a@neo.test");

    await second.neo.auth.logout();
    expect(second.requests[0]?.url).toBe("https://api.test/api/account/token/revoke");
    expect(bodyOf(second.requests[0])).toEqual({ refreshToken: "refresh-a1" });
    expect(storage.has("neo.tokens")).toBe(false);
  });

  it("creates the guest credential before sending and reuses it", async () => {
    const devices = new MemoryDeviceCredentialStore();
    const seen: unknown[] = [];
    const { neo } = client(
      (r) => {
        seen.push({ body: bodyOf(r), storedAtSend: devices.load() });
        return {
          status: 200,
          body: { ...token("g1"), user: { ...user, email: "", isGuest: true } },
        };
      },
      { deviceCredentialStore: devices },
    );
    await neo.auth.loginAsGuest();
    await neo.auth.loginAsGuest();

    const [a, b] = seen as {
      body: { deviceId: string; deviceSecret: string };
      storedAtSend: unknown;
    }[];
    expect(a?.body.deviceId).toMatch(/^[0-9a-f]{32}$/);
    expect(a?.body.deviceSecret).toMatch(/^[A-Za-z0-9_-]{43}$/);
    expect(a?.storedAtSend).toEqual({
      deviceId: a?.body.deviceId,
      deviceSecret: a?.body.deviceSecret,
    });
    expect(b?.body).toEqual(a?.body);
    expect(neo.auth.user?.isGuest).toBe(true);
  });

  it("sends the guest display name and changes it later", async () => {
    const seen: { url: string; method: string; body: unknown }[] = [];
    const { neo } = client((r) => {
      seen.push({ url: path(r), method: r.method, body: bodyOf(r) });
      if (path(r) === "/api/account/guest") {
        return {
          status: 200,
          body: { ...token("g1"), user: { ...user, displayName: "새싹", isGuest: true } },
        };
      }
      return { status: 200, body: { ...user, displayName: "용사", isGuest: true } };
    });

    await neo.auth.loginAsGuest("새싹");
    expect(seen[0]?.body).toMatchObject({ displayName: "새싹" });
    expect(neo.auth.user?.displayName).toBe("새싹");

    const changed = await neo.auth.changeDisplayName("용사");
    expect(changed.isSuccess).toBe(true);
    expect(seen[1]).toMatchObject({
      url: "/api/account/me/display-name",
      method: "PUT",
      body: { displayName: "용사" },
    });
    expect(neo.auth.user?.displayName).toBe("용사");
  });

  it("clears the guest credential on upgrade and when the device was already upgraded", async () => {
    const storage = new Map<string, string>();
    const local = {
      getItem: (k: string) => storage.get(k) ?? null,
      setItem: (k: string, v: string) => void storage.set(k, v),
      removeItem: (k: string) => void storage.delete(k),
    };
    const devices = new StorageDeviceCredentialStore(local);
    let upgraded = false;
    const { neo } = client(
      (r) => {
        if (path(r) === "/api/account/guest") {
          return upgraded
            ? { status: 409, body: { code: "account.guest_upgraded", detail: "upgraded" } }
            : { status: 200, body: token("g1") };
        }
        if (path(r) === "/api/account/guest/upgrade") return { status: 200, body: token("u1") };
        return { status: 404 };
      },
      { deviceCredentialStore: devices },
    );
    await neo.auth.loginAsGuest();
    expect(storage.has("neo.device")).toBe(true);
    expect((await neo.auth.upgradeGuest("a@neo.test", "Passw0rd!")).isSuccess).toBe(true);
    expect(storage.has("neo.device")).toBe(false);

    await neo.auth.logout();
    devices.save({ deviceId: "d".repeat(32), deviceSecret: "s".repeat(43) });
    upgraded = true;
    expect((await neo.auth.loginAsGuest()).error?.code).toBe("account.guest_upgraded");
    expect(storage.has("neo.device")).toBe(false);
  });

  it("logs in with an Apple ID token anonymously and links with the session token", async () => {
    const { neo, requests } = client((r) => ({
      status: 200,
      body: token(path(r).endsWith("link") ? "linked" : "apple"),
    }));
    await neo.auth.loginWithIdToken("Apple", "id-token", { nonce: "n-1", displayName: "Neo" });
    await neo.auth.linkIdToken("Google", "google-id-token");

    expect(requests[0]?.headers.Authorization).toBeUndefined();
    expect(bodyOf(requests[0])).toMatchObject({
      provider: "Apple",
      idToken: "id-token",
      nonce: "n-1",
      displayName: "Neo",
    });
    expect(requests[1]?.headers.Authorization).toBe("Bearer apple");
  });

  it("returns not_signed_in without sending when there is no session", async () => {
    const { neo, requests } = client(() => ({ status: 200 }));
    expect((await neo.auth.me()).error?.code).toBe("not_signed_in");
    expect(requests).toHaveLength(0);
  });
});

describe("generated-code bridges", () => {
  it("createNeoMutator throws ApiException and passes headers through the session", async () => {
    const { neo, requests } = client((r) =>
      path(r) === "/api/account/token"
        ? { status: 200, body: token("a1") }
        : { status: 409, body: { code: "conflict", detail: "dup" } },
    );
    await neo.auth.login("a@neo.test", "pw");
    const mutator = createNeoMutator(neo);
    const error = await mutator("/api/notes", {
      method: "POST",
      body: JSON.stringify({ a: 1 }),
      headers: { "If-Match": '"3"' },
    }).catch((e: unknown) => e);

    expect(error).toBeInstanceOf(ApiException);
    expect((error as ApiException).status).toBe(409);
    expect(requests.at(-1)?.headers["if-match"]).toBe('"3"');
    expect(requests.at(-1)?.headers.Authorization).toBe("Bearer a1");
  });

  it("neo.fetch returns a Response for @neo/client (orval hooks) with the session token", async () => {
    const { neo, requests } = client((r) =>
      path(r) === "/api/account/token"
        ? { status: 200, body: token("a1") }
        : { status: 200, body: { id: 5 }, headers: { ETag: '"2"' } },
    );
    await neo.auth.login("a@neo.test", "pw");
    const response = await neo.fetch("/api/notes/5", { headers: { "Accept-Language": "ko" } });

    expect(response.status).toBe(200);
    expect(response.headers.get("ETag")).toBe('"2"');
    expect(await response.json()).toEqual({ id: 5 });
    expect(requests.at(-1)?.headers.Authorization).toBe("Bearer a1");
  });
});
