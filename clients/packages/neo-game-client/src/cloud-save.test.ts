import { afterEach, beforeEach, expect, test, vi } from "vitest";
import { CloudSave, NeoClient } from "./index";

type Kept = { coins: number };
const read = (raw: unknown) =>
  typeof (raw as Kept | null)?.coins === "number" ? (raw as Kept) : null;

/** 서버의 저장 하나와 기기 여럿. */
function world() {
  const server = { data: null as unknown, version: 0, mode: "ok" as "ok" | "down" | "lost" };
  const device = () => {
    const kept = new Map<string, string>();
    const storage = {
      getItem: (key: string) => kept.get(key) ?? null,
      setItem: (key: string, value: string) => void kept.set(key, value),
      removeItem: (key: string) => void kept.delete(key),
    };
    const neo = new NeoClient({
      baseUrl: "https://api.test",
      transport: async (request) => {
        if (server.mode === "down") throw new TypeError("offline");
        if (request.method === "GET") {
          const body = { data: server.data, version: server.version, updatedAtUtc: null };
          return { status: 200, header: () => null, body: JSON.stringify(body) };
        }
        if (request.headers["If-Match"] !== `"${server.version}"`)
          return { status: 412, header: () => null, body: "" };
        server.data = JSON.parse(request.body ?? "null");
        server.version++;
        if (server.mode === "lost") throw new TypeError("답을 못 받았다");
        return { status: 204, header: () => null, body: "" };
      },
    });
    return { kept, start: () => new CloudSave<Kept>(neo, { slot: "x", key: "k", read, storage }) };
  };
  return { server, device };
}

beforeEach(() => void vi.useFakeTimers());
afterEach(() => void vi.useRealTimers());
const pass = (ms: number) => vi.advanceTimersByTimeAsync(ms);

test("바뀐 것을 모아 한 번 보내고, 다른 기기에서 이어 한다", async () => {
  const { server, device } = world();
  const phone = device().start();
  expect(await phone.open()).toEqual({ ok: true, value: null });
  phone.save({ coins: 1 });
  phone.save({ coins: 2 });
  expect(phone.state.status).toBe("saving");
  await pass(1500);
  expect(server).toMatchObject({ data: { coins: 2 }, version: 1 });
  expect(phone.state.status).toBe("saved");

  const pc = device().start();
  expect(await pc.open()).toEqual({ ok: true, value: { coins: 2 } });
  pc.save({ coins: 3 });
  await pc.flush();

  // 폰으로 돌아오면 PC 에서 한 것이 보인다
  const seen = vi.fn();
  phone.onReplaced(seen);
  await phone.refresh();
  expect(seen).toHaveBeenCalledWith({ coins: 3 });
  phone.save({ coins: 4 });
  await phone.flush();
  expect(server).toMatchObject({ data: { coins: 4 }, version: 3 });
});

test("끊겨도 이 기기에 남고, 다시 켜거나 이어지면 보낸다", async () => {
  const { server, device } = world();
  const phone = device();
  const first = phone.start();
  await first.open();
  first.save({ coins: 1 });
  await first.flush();
  server.mode = "down";
  first.save({ coins: 2 });
  await first.flush();
  expect(first.state.status).toBe("offline");

  const again = phone.start();
  expect(await again.open()).toEqual({ ok: true, value: { coins: 2 } });
  expect(again.state.status).toBe("offline");
  server.mode = "ok";
  await pass(10_000);
  expect(server.data).toEqual({ coins: 2 });
  expect(again.state.status).toBe("saved");

  server.mode = "down";
  expect(await device().start().open()).toMatchObject({ ok: false, reason: "network" });
});

test("보낸 것이 들어갔는데 답만 못 받았으면 겹친 것으로 보지 않는다", async () => {
  const { server, device } = world();
  const phone = device().start();
  await phone.open();
  server.mode = "lost";
  phone.save({ coins: 1 });
  await phone.flush();
  expect(phone.state.status).toBe("offline");
  server.mode = "ok";
  await pass(10_000);
  expect(phone.state).toEqual({ status: "saved", conflict: null });
  phone.save({ coins: 2 });
  await phone.flush();
  expect(server).toMatchObject({ data: { coins: 2 }, version: 2 });
});

test.each(["mine", "theirs"] as const)(
  "두 기기에서 따로 했으면 묻고, %s 를 남긴다",
  async (which) => {
    const { server, device } = world();
    const phone = device().start();
    const pc = device().start();
    await phone.open();
    await pc.open();
    phone.save({ coins: 1 });
    await phone.flush();
    pc.save({ coins: 9 });
    await pc.flush();
    expect(pc.state.conflict).toMatchObject({ mine: { coins: 9 }, theirs: { coins: 1 } });
    await pass(60_000);
    expect(server.data).toEqual({ coins: 1 });

    pc.keep(which);
    await pc.flush();
    expect(pc.state).toEqual({ status: "saved", conflict: null });
    expect(server.data).toEqual({ coins: which === "mine" ? 9 : 1 });
  },
);

test("계정 없이 하던 것은 빈 계정으로 옮기고, 계정에도 있으면 묻는다", async () => {
  const { server, device } = world();
  const phone = device().start();
  expect(await phone.open({ coins: 5 })).toEqual({ ok: true, value: { coins: 5 } });
  await pass(0);
  expect(server.data).toEqual({ coins: 5 });

  const pc = device().start();
  await pc.open({ coins: 7 });
  expect(pc.state.conflict).toMatchObject({ mine: { coins: 7 }, theirs: { coins: 5 } });
  expect(server.data).toEqual({ coins: 5 });
});

test("모르는 새 형식은 덮어쓰지 않는다", async () => {
  const { server, device } = world();
  Object.assign(server, { data: { gems: 1 }, version: 4 });
  expect(await device().start().open({ coins: 5 })).toEqual({ ok: false, reason: "unreadable" });
  expect(server.data).toEqual({ gems: 1 });
});

test("로그아웃하면 다 보낸 것만 이 기기에서 지운다", async () => {
  const { server, device } = world();
  const phone = device();
  const save = phone.start();
  await save.open();
  save.save({ coins: 1 });
  await save.flush();
  save.close();
  expect(phone.kept.size).toBe(0);

  const next = phone.start();
  await next.open();
  server.mode = "down";
  next.save({ coins: 2 });
  await next.flush();
  next.close();
  expect(phone.kept.size).toBe(1);
});
