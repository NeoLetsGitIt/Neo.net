import { beforeEach, expect, test, vi } from "vitest";
import type { Room } from "./types";

// 나간 직후: 나가기 전에 보낸 방 상태가 허브로 늦게 온다 (HTTP 응답과 허브 메시지는 서로 순서가 없다)
const { handlers } = vi.hoisted(() => ({
  handlers: new Map<string, (value: unknown) => void>(),
}));

vi.mock("react", () => ({
  useSyncExternalStore: (_: unknown, read: () => unknown) => read(),
}));
vi.mock("@neo/game-client/realtime", () => ({
  NeoRealtimeConnection: class {
    on(name: string, handler: (value: unknown) => void) {
      handlers.set(name, handler);
    }
    onKicked() {}
    onStateChanged() {}
    onClosed() {}
    start = async () => ({ isSuccess: true });
  },
}));

const room = (id: string, seq: number) => ({ id, seq }) as Room;
const ok = (value: unknown) => ({ isSuccess: true, value });
vi.mock("@neo/game-client", async (original) => ({
  ...(await original<object>()),
  NeoClient: class {
    auth = {
      restoreOrGuest: async () => ok(undefined),
      user: null,
      externalProviders: async () => ok([]),
    };
    get = async (path: string) => ok(path.endsWith("/me") ? { handle: "나" } : []);
    post = async (path: string) => ok(path.endsWith("/leave") ? undefined : room("a", 5));
  },
}));

vi.stubGlobal("window", {
  location: { origin: "http://localhost", search: "", hash: "", pathname: "/" },
  localStorage: { getItem: () => null, setItem: () => {}, removeItem: () => {} },
  sessionStorage: { getItem: () => null, setItem: () => {}, removeItem: () => {} },
});

beforeEach(() => handlers.clear());

test("나간 방의 늦은 상태는 버리고, 다시 들어가면 받는다", async () => {
  const session = await import("./session");
  await session.start();
  const current = () => session.useSession().room;
  const receive = (value: Room) => handlers.get("board.room")?.(value);

  await session.joinRoom("a");
  receive(room("a", 6));
  expect(current()?.seq).toBe(6);

  await session.roomCommand("leave");
  receive(room("a", 7));
  expect(current()).toBeNull();

  await session.joinRoom("a");
  receive(room("a", 8));
  expect(current()?.seq).toBe(8);
});
