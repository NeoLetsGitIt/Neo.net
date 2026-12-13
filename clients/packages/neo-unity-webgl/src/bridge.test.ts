/**
 * 브리지 테스트. 앞의 둘은 서버 없이, 마지막은 NEO_GAME_IT_URL(실제 Heroes 서버)이 있을 때만:
 *   $env:NEO_GAME_IT_URL="http://localhost:5190"; npx vitest run -w @neo/unity-webgl
 */
import { NeoClient } from "@neo/game-client";
import { describe, expect, it } from "vitest";
import { type BridgeCallbacks, BridgeState, NeoRealtimeBridge } from "./bridge";

interface Recorded {
  messages: { handle: number; method: string; args: unknown[] }[];
  states: number[];
  closed: string[];
  completed: Map<number, { status: number; result: string; error: string }>;
}

function recorder(bridge: NeoRealtimeBridge, token: () => Promise<string | null>) {
  const r: Recorded = { messages: [], states: [], closed: [], completed: new Map() };
  const callbacks: BridgeCallbacks = {
    onMessage: (handle, method, argsJson) =>
      r.messages.push({ handle, method, args: JSON.parse(argsJson) as unknown[] }),
    onState: (_, state) => r.states.push(state),
    onClosed: (_, error) => r.closed.push(error),
    // C# 처럼 비동기로 답한다
    onToken: (_, requestId) => void token().then((t) => bridge.provideToken(requestId, t)),
    onCompleted: (requestId, status, result, error) =>
      r.completed.set(requestId, { status, result, error }),
  };
  bridge.setCallbacks(callbacks);
  return r;
}

async function waitFor(condition: () => boolean, timeoutMs = 10_000) {
  const until = Date.now() + timeoutMs;
  while (!condition()) {
    if (Date.now() > until) throw new Error("시간 안에 조건이 맞지 않았습니다.");
    await new Promise((resolve) => setTimeout(resolve, 20));
  }
}

describe("NeoRealtimeBridge", () => {
  it("asks C# for the token and reports a failed start with state and status", async () => {
    const bridge = new NeoRealtimeBridge();
    let asked = 0;
    const r = recorder(bridge, async () => {
      asked++;
      return "token";
    });
    const handle = bridge.create(
      "http://127.0.0.1:9/hubs/none",
      JSON.stringify({ reconnectDelaysMs: [] }),
    );
    bridge.start(handle, 1);
    await waitFor(() => r.completed.has(1));

    expect(asked).toBe(1);
    expect(r.completed.get(1)?.status).toBe(-1);
    expect(r.completed.get(1)?.error).not.toBe("");
    expect(r.states).toEqual([BridgeState.connecting, BridgeState.disconnected]);
    expect(bridge.state(handle)).toBe(BridgeState.disconnected);
    bridge.dispose(handle);
  });

  it("answers unknown handles without throwing", async () => {
    const bridge = new NeoRealtimeBridge();
    const r = recorder(bridge, async () => null);
    bridge.invoke(42, 7, "x", "[]");
    bridge.stop(42, 8);
    expect(r.completed.get(7)?.status).toBe(-1);
    expect(r.completed.get(8)?.status).toBe(0);
    expect(bridge.connectionId(42)).toBe("");
    bridge.provideToken(999, "ignored");
  });
});

const baseUrl = (globalThis as { process?: { env: Record<string, string | undefined> } }).process
  ?.env.NEO_GAME_IT_URL;

describe.skipIf(!baseUrl)("NeoRealtimeBridge — real server (Heroes)", () => {
  it("connects with the C#-provided token, receives pushes, maps 401", async () => {
    const neo = new NeoClient({ baseUrl: baseUrl ?? "", language: "en" });
    const email = `bridge-${crypto.randomUUID()}@neo.test`;
    expect((await neo.auth.register({ email, password: "Passw0rd!" })).isSuccess).toBe(true);
    expect((await neo.auth.login(email, "Passw0rd!")).isSuccess).toBe(true);

    const bridge = new NeoRealtimeBridge();
    let signedIn = true;
    const r = recorder(bridge, () =>
      signedIn ? neo.auth.getAccessToken() : Promise.resolve(null),
    );
    const url = new URL("hubs/heroes", `${baseUrl}/`).toString();
    const handle = bridge.create(url, "{}");
    bridge.on(handle, "heroes.registered");
    bridge.start(handle, 1);
    await waitFor(() => r.completed.has(1));
    expect(r.completed.get(1)).toEqual({ status: 0, result: "", error: "" });
    expect(bridge.state(handle)).toBe(BridgeState.connected);
    expect(bridge.connectionId(handle)).not.toBe("");

    const comics = await neo.get<{ id: number }[]>("api/heroes/comics");
    const heroName = `Bridge ${Date.now()}`;
    const created = await neo.post("api/heroes", {
      heroName,
      firstName: "Web",
      lastName: "GL",
      comicId: comics.value?.[0]?.id,
    });
    expect(created.isSuccess, created.error?.toString()).toBe(true);
    await waitFor(() =>
      r.messages.some(
        (m) =>
          m.method === "heroes.registered" &&
          (m.args[0] as { heroName: string }).heroName === heroName,
      ),
    );

    bridge.stop(handle, 2);
    await waitFor(() => r.completed.has(2));
    await waitFor(() => r.closed.length === 1);
    expect(bridge.state(handle)).toBe(BridgeState.disconnected);

    signedIn = false;
    const anonymous = bridge.create(url, "{}");
    bridge.start(anonymous, 3);
    await waitFor(() => r.completed.has(3));
    expect(r.completed.get(3)?.status).toBe(401);
    bridge.dispose(anonymous);
    bridge.dispose(handle);
  }, 30_000);
});
