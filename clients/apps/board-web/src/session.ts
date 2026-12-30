/** 서버 접속과 화면 상태. SDK(@neo/game-client)로 게스트 로그인 · REST · 허브를 다루고, 화면은 useSession 으로 읽는다. */
import {
  type ApiResult,
  type ExternalProviderDto,
  NeoClient,
  newLoginState,
  StorageDeviceCredentialStore,
  StorageTokenStore,
} from "@neo/game-client";
import { NeoRealtimeConnection } from "@neo/game-client/realtime";
import { useSyncExternalStore } from "react";
import { APP_RETURN, isApp, launchUrl, onAppReturn, openBrowser, serverUrl } from "./server";
import type { GameInfo, Invite, Room, RoomMode, RoomSummary } from "./types";

export interface SessionState {
  phase: "loading" | "server" | "handle" | "ready" | "kicked" | "failed";
  handle: string | null;
  games: GameInfo[];
  rooms: RoomSummary[];
  room: Room | null;
  invites: Invite[];
  toast: { id: number; text: string } | null;
  online: boolean;
  /** 소셜 로그인을 쓸 수 있는 제공자 (서버에 키가 있는 것만). */
  providers: ExternalProviderDto[];
  /** 소셜 계정으로 로그인했다 — 아니면 이 브라우저에만 있는 손님 계정. */
  member: boolean;
}

// 한 브라우저에서 여러 명으로 시험할 때: ?profile=이름 마다 다른 계정
const profile = new URLSearchParams(window.location.search).get("profile") ?? "";
// 앱은 서버 주소를 바꿀 수 있으니 계정도 서버마다 따로 둔다
const suffix = `${profile ? `.${profile}` : ""}${isApp && serverUrl ? `.${new URL(serverUrl).host}` : ""}`;

const neo = new NeoClient({
  // 주소를 아직 모르면 쓰이지 않는 값. iOS 앱의 출처(capacitor://)는 NeoClient 가 받지 않는다
  baseUrl: serverUrl ?? "http://localhost",
  language: "ko",
  deviceName: isApp ? "app" : "web",
  tokenStore: new StorageTokenStore(window.localStorage, `neo.board.tokens${suffix}`),
  deviceCredentialStore: new StorageDeviceCredentialStore(
    window.localStorage,
    `neo.board.device${suffix}`,
  ),
});

let state: SessionState = {
  phase: "loading",
  handle: null,
  games: [],
  rooms: [],
  room: null,
  invites: [],
  toast: null,
  online: false,
  providers: [],
  member: false,
};
const listeners = new Set<() => void>();
let hub: NeoRealtimeConnection | null = null;
let clockOffset = 0;
let toastId = 0;

function set(change: Partial<SessionState>) {
  state = { ...state, ...change };
  for (const listener of listeners) listener();
}

export function useSession(): SessionState {
  return useSyncExternalStore(
    (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    () => state,
  );
}

/** 서버 시각 (밀리초) — 실시간 게임과 남은 시간 표시에 쓴다. */
export const serverNow = () => Date.now() + clockOffset;

export function toast(text: string) {
  const id = ++toastId;
  set({ toast: { id, text } });
  setTimeout(() => {
    if (state.toast?.id === id) set({ toast: null });
  }, 2600);
}

function unwrap<T>(result: ApiResult<T>): T | null {
  if (result.isSuccess) return result.value;
  toast(result.error.message);
  return null;
}

/** 방금 나온 세션. 나오기 전에 보낸 상태가 늦게 와도 그 세션으로 되돌아가지 않게 한다. */
let left: string | null = null;

/** 늦게 도착한 옛 상태는 버린다. */
function receive(room: Room) {
  if (room.id === left) return;
  if (state.room && state.room.id === room.id && room.seq < state.room.seq) return;
  set({ room, invites: state.invites.filter((i) => i.id !== room.id) });
}

function enter(room: Room | null): boolean {
  if (!room) return false;
  left = null; // 나왔던 세션에 다시 들어갈 수도 있다
  receive(room);
  return true;
}

/** 앱: 서버 주소를 다시 적는 화면으로. */
export const changeServer = () => set({ phase: "server" });

const loginState = `neo.board.login${suffix}`;
// 앱은 브라우저에 다녀오는 동안 꺼질 수 있다
const loginStates = isApp ? window.localStorage : window.sessionStorage;

/** 소셜 로그인하러 떠난다. 손님이면 지금 아이디를 지닌 채 회원이 되고, 이미 쓰던 소셜 계정이면 그 계정으로 바뀐다. */
export async function signInWith(provider: string) {
  const key = newLoginState();
  loginStates.setItem(loginState, key);
  if (isApp) {
    await openBrowser(await neo.auth.startAppLogin(provider, APP_RETURN, key));
    return;
  }
  const url = unwrap(await neo.auth.startWebLogin(provider, import.meta.env.BASE_URL, key));
  if (url) window.location.assign(url);
}

/** 앱: 브라우저에서 돌아온 주소로 로그인을 마친다. 이 앱이 시작한 로그인이 아니면 무시한다. */
async function finishAppSignIn(url: string | undefined): Promise<boolean> {
  const key = loginStates.getItem(loginState);
  if (!key || !url?.startsWith(`${APP_RETURN}#`)) return false;
  loginStates.removeItem(loginState); // 한 번만 쓴다
  const result = await neo.auth.finishWebLogin(url.slice(APP_RETURN.length), key);
  return result !== null && unwrap(result) !== null;
}

/** 소셜 로그인에서 돌아왔으면 마친다. */
async function finishSignIn() {
  if (isApp) {
    if (await finishAppSignIn(await launchUrl())) toast("로그인했습니다.");
    // 켜져 있던 앱: 바뀐 계정으로 처음부터 다시 연다
    onAppReturn((url) => void finishAppSignIn(url).then((ok) => ok && window.location.reload()));
    return;
  }
  if (!window.location.hash) return;
  const result = await neo.auth.finishWebLogin(
    window.location.hash,
    loginStates.getItem(loginState),
  );
  if (!result) return;
  // 토큰이 주소와 방문 기록에 남지 않게 지운다
  window.history.replaceState(null, "", window.location.pathname + window.location.search);
  loginStates.removeItem(loginState);
  if (unwrap(result)) toast("로그인했습니다.");
}

/** 로그아웃하면 이 브라우저는 새 손님으로 시작한다. */
export async function signOut() {
  await neo.auth.logout();
  window.location.reload();
}

export async function start() {
  if (!serverUrl) {
    set({ phase: "server" });
    return;
  }

  await finishSignIn();
  if (!(await neo.auth.restore()) && !(await neo.auth.loginAsGuest()).isSuccess) {
    set({ phase: "failed" });
    return;
  }

  let me = await neo.get<{ handle: string | null }>("api/board/me");
  if (!me.isSuccess && me.error.status === 401) {
    await neo.auth.loginAsGuest();
    me = await neo.get<{ handle: string | null }>("api/board/me");
  }
  const games = await neo.get<GameInfo[]>("api/board/games");
  if (!me.isSuccess || !games.isSuccess) {
    set({ phase: "failed" });
    return;
  }

  const providers = await neo.auth.externalProviders();
  set({
    games: games.value,
    handle: me.value.handle,
    providers: providers.isSuccess ? providers.value : [],
    member: neo.auth.user?.isGuest === false,
  });
  if (me.value.handle) await connect();
  else set({ phase: "handle" });
}

export async function setHandle(handle: string) {
  const saved = unwrap(await neo.put<{ handle: string }>("api/board/me", { handle }));
  if (!saved) return;
  set({ handle: saved.handle });
  if (!hub) await connect();
}

async function connect() {
  hub = new NeoRealtimeConnection(neo, "hubs/board", {
    reconnectDelaysMs: [0, 1000, 2000, 5000, 5000, 10_000, 10_000, 30_000, 30_000],
  });
  hub.on<Room>("board.room", receive);
  hub.on<{ id: string; reason: string }>("board.closed", ({ id, reason }) => {
    if (state.room?.id !== id) return;
    set({ room: null });
    toast(reason);
    void refreshRooms();
  });
  hub.on<Invite>("board.invite", (invite) =>
    set({ invites: [...state.invites.filter((i) => i.id !== invite.id), invite] }),
  );
  hub.on("board.lobby", () => void refreshRooms());
  hub.onKicked(() => set({ phase: "kicked", online: false }));
  hub.onStateChanged((next) => {
    set({ online: next === "connected" });
    if (next === "connected") void resume();
  });
  hub.onClosed(() => {
    if (state.phase === "ready") set({ online: false });
  });
  const started = await hub.start();
  set({ phase: started.isSuccess ? "ready" : "failed" });
}

/** (다시) 연결된 뒤: 시계를 맞추고 하던 세션을 받아 온다. */
async function resume() {
  if (!hub) return;
  try {
    let best = Number.POSITIVE_INFINITY;
    for (let i = 0; i < 4; i++) {
      const sent = Date.now();
      const now = await hub.invoke<number>("Now");
      const round = Date.now() - sent;
      if (round < best) {
        best = round;
        clockOffset = now + round / 2 - Date.now();
      }
    }
    const room = await hub.invoke<Room | null>("Resume");
    if (room) receive(room);
    else set({ room: null });
  } catch {
    // 끊겼다 — 다시 연결되면 또 부른다
  }
  await refreshRooms();
}

export async function refreshRooms() {
  const rooms = await neo.get<RoomSummary[]>("api/board/rooms");
  if (rooms.isSuccess) set({ rooms: rooms.value });
}

export interface NewRoom {
  game: string;
  title: string;
  mode: RoomMode;
  capacity: number;
  password: string;
  invites: string[];
}

export async function createRoom(request: NewRoom): Promise<boolean> {
  return enter(unwrap(await neo.post<Room>("api/board/rooms", request)));
}

export async function joinRoom(id: string, password?: string): Promise<boolean> {
  return enter(unwrap(await neo.post<Room>(`api/board/rooms/${id}/join`, { password })));
}

export const dismissInvite = (id: string) =>
  set({ invites: state.invites.filter((i) => i.id !== id) });

export async function roomCommand(
  command: "start" | "again" | "leave" | "kick" | "invite",
  body: Record<string, unknown> = {},
): Promise<boolean> {
  const id = state.room?.id;
  if (!id) return false;
  const result = await neo.post<void>(`api/board/rooms/${id}/${command}`, body);
  if (!result.isSuccess) {
    toast(result.error.message);
    return false;
  }
  if (command === "leave") {
    left = id;
    set({ room: null });
    void refreshRooms();
  }
  return true;
}

/** 게임 행동. 거절되면 까닭을 보여 주고 false. */
export async function act(action: Record<string, unknown>): Promise<boolean> {
  if (!hub || !state.room) return false;
  try {
    const { error } = await hub.invoke<{ error: string | null }>("Act", state.room.id, action);
    if (error) toast(error);
    return !error;
  } catch {
    toast("서버와 연결이 끊겼습니다. 다시 연결하는 중입니다.");
    return false;
  }
}
