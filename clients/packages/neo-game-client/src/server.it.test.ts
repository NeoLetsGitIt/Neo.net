/**
 * 실제 서버 통합 테스트 — NEO_GAME_IT_URL 이 있을 때만 돈다 (없으면 건너뜀).
 * Heroes 를 띄워 시험한다 (게스트를 켜고, 중복 접속은 KickPrevious):
 *   $env:Neo__Identity__Guest__Enabled="true"; $env:Neo__Realtime__DuplicateConnections="KickPrevious"
 *   dotnet run --project src/Services/Heroes/Neo.Heroes.Web --urls http://localhost:5190
 *   $env:NEO_GAME_IT_URL="http://localhost:5190"; npx vitest run -w @neo/game-client
 */
import { describe, expect, it } from "vitest";
import { NeoClient } from "./index";
import { NeoRealtimeConnection } from "./realtime";

const baseUrl = (globalThis as { process?: { env: Record<string, string | undefined> } }).process
  ?.env.NEO_GAME_IT_URL;
const password = "Passw0rd!";

interface Comic {
  id: number;
  name: string;
}
interface Hero {
  id: number;
  heroName: string;
}

const newClient = (now?: () => number) =>
  new NeoClient({ baseUrl: baseUrl ?? "", language: "en", ...(now && { now }) });

async function signedIn(now?: () => number) {
  const neo = newClient(now);
  const email = `ts-${crypto.randomUUID()}@neo.test`;
  expect((await neo.auth.register({ email, password })).isSuccess).toBe(true);
  const login = await neo.auth.login(email, password);
  expect(login.isSuccess, login.error?.toString()).toBe(true);
  return { neo, email };
}

describe.skipIf(!baseUrl)("real server (Heroes)", () => {
  it("logs in, refreshes, calls APIs, maps server errors in the request language", async () => {
    let shift = 0;
    const { neo } = await signedIn(() => Date.now() + shift);
    expect((await neo.auth.me()).value?.email).toMatch(/@neo\.test$/);

    shift = 59 * 60_000; // 만료 60초 안으로 → 다음 요청 전에 갱신
    const comics = await neo.get<Comic[]>("api/heroes/comics");
    expect(comics.isSuccess, comics.error?.toString()).toBe(true);
    expect(neo.auth.refreshCount).toBe(1);

    const invalid = await neo.post<Hero>("api/heroes", {
      heroName: "",
      firstName: "",
      lastName: "",
      comicId: 0,
    });
    expect(invalid.status).toBe(400);
    expect(invalid.error?.field("heroName")).toBeTruthy();

    await neo.auth.logout();
    expect((await neo.post("api/heroes", {})).error?.code).toBe("unauthorized");
  });

  it("guest login is stable per device and upgrades to an email account with the same user id", async () => {
    const neo = newClient();
    const first = await neo.auth.loginAsGuest();
    expect(first.isSuccess, first.error?.toString()).toBe(true);
    expect(first.value?.user.isGuest).toBe(true);
    await neo.auth.logout();

    const again = await neo.auth.loginAsGuest(); // 같은 기기 자격 증명 (메모리 저장소)
    expect(again.value?.user.id).toBe(first.value?.user.id);

    const upgraded = await neo.auth.upgradeGuest(`guest-${crypto.randomUUID()}@neo.test`, password);
    expect(upgraded.isSuccess, upgraded.error?.toString()).toBe(true);
    expect(upgraded.value?.user.id).toBe(first.value?.user.id);
    expect(upgraded.value?.user.isGuest).toBe(false);
  });

  it("rejects an invalid Apple ID token with a mapped error", async () => {
    const result = await newClient().auth.loginWithIdToken("Apple", "not-a-jwt");
    expect(result.isFailure).toBe(true);
    expect([400, 401]).toContain(result.status); // 401 external_token_invalid, ClientIds 가 없으면 400 provider_disabled
  });

  it("realtime: receives pushes with the session token and is kicked by a second connection", async () => {
    const { neo, email } = await signedIn();
    const hub = new NeoRealtimeConnection(neo, "/hubs/heroes");
    const received: { heroName: string }[] = [];
    hub.on<{ heroName: string }>("heroes.registered", (m) => received.push(m));
    const started = await hub.start();
    expect(started.isSuccess, started.error?.toString()).toBe(true);
    expect(hub.state).toBe("connected");

    const comics = await neo.get<Comic[]>("api/heroes/comics");
    const heroName = `TS ${Date.now()}`;
    const created = await neo.post<Hero>("api/heroes", {
      heroName,
      firstName: "Type",
      lastName: "Script",
      comicId: comics.value?.[0]?.id,
    });
    expect(created.isSuccess, created.error?.toString()).toBe(true);
    await waitFor(() => received.some((m) => m.heroName === heroName));

    // 같은 사용자의 다른 기기 → 서버가 이전 연결에 neo.kicked
    const kicked = new Promise<string>((resolve) => hub.onKicked(resolve));
    const other = newClient();
    await other.auth.login(email, password);
    const second = new NeoRealtimeConnection(other, "/hubs/heroes", { webSocketsOnly: true });
    expect((await second.start()).isSuccess).toBe(true);
    expect(await kicked).toBeTruthy();
    expect(hub.wasKicked).toBe(true);
    await waitFor(() => hub.state === "disconnected");
    await second.stop();

    const anonymous = await new NeoRealtimeConnection(newClient(), "/hubs/heroes").start();
    expect(anonymous.error?.code).toBe("not_signed_in");
  }, 30_000);
});

async function waitFor(condition: () => boolean, timeoutMs = 10_000) {
  const until = Date.now() + timeoutMs;
  while (!condition()) {
    if (Date.now() > until) throw new Error("시간 안에 조건이 맞지 않았습니다.");
    await new Promise((r) => setTimeout(r, 50));
  }
}
