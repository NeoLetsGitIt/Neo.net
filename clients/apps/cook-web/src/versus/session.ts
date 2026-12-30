/**
 * 대전 서버(samples/Board 의 보드게임 서버)와의 연결. 별명 · 로그인은 보드게임과 같은 것을 쓴다.
 * 판정은 모두 서버가 하고, 여기는 보내고 받기만 한다.
 */
import {
  type ApiResult,
  createWebLogin,
  type ExternalProviderDto,
  NeoClient,
  StorageDeviceCredentialStore,
  StorageTokenStore,
} from "@neo/game-client";
import { NeoRealtimeConnection } from "@neo/game-client/realtime";
import { useSyncExternalStore } from "react";
import type { DuelView } from "./view";

export const gameId = "cook-duel";

type Mode = "public" | "password" | "invite";
type Status = "waiting" | "playing" | "finished";
/** 목록 한 줄: 난입을 받고 있거나 겨루고 있는 사람. */
export interface Rival {
  id: string;
  host: string;
  mode: Mode;
  status: Status;
  canJoin: boolean;
}

export interface Room {
  id: string;
  seq: number;
  mode: Mode;
  status: Status;
  you: number;
  players: { name: string; connected: boolean; left: boolean; again: boolean }[];
  play: {
    deadline: number | null;
    result: { scores: number[]; winners: number[] } | null;
    view: DuelView;
  } | null;
}

export interface Session {
  /** name: 별명을 정해야 한다. kicked: 다른 창에서 같은 계정으로 접속했다. */
  phase: "loading" | "name" | "ready" | "failed" | "kicked";
  online: boolean;
  name: string | null;
  rivals: Rival[];
  room: Room | null;
  providers: ExternalProviderDto[];
  /** 소셜 계정으로 로그인했다. 아니면 이 브라우저에만 있는 손님. */
  isMember: boolean;
  /** 방금 거절된 까닭. */
  notice: { id: number; text: string } | null;
}

// 한 브라우저에서 여러 명으로 시험할 때: ?profile=이름 마다 다른 계정 (보드게임과 같다)
const profile = new URLSearchParams(window.location.search).get("profile");
const suffix = profile ? `.${profile}` : "";

const neo = new NeoClient({
  baseUrl: window.location.origin,
  language: "ko",
  deviceName: "web",
  tokenStore: new StorageTokenStore(window.localStorage, `neo.board.tokens${suffix}`),
  deviceCredentialStore: new StorageDeviceCredentialStore(
    window.localStorage,
    `neo.board.device${suffix}`,
  ),
});
const webLogin = createWebLogin(neo.auth, {
  stateKey: `neo.cook.login${suffix}`,
  returnUrl: window.location.pathname,
});

let state: Session = {
  phase: "loading",
  online: false,
  name: null,
  rivals: [],
  room: null,
  providers: [],
  isMember: false,
  notice: null,
};
const listeners = new Set<() => void>();
let hub: NeoRealtimeConnection | null = null;
let clockOffset = 0;

function set(change: Partial<Session>) {
  state = { ...state, ...change };
  for (const listener of listeners) listener();
}
export const useVersus = () =>
  useSyncExternalStore(
    (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    () => state,
  );

export const serverNow = () => Date.now() + clockOffset;
export const notify = (text: string) => set({ notice: { id: (state.notice?.id ?? 0) + 1, text } });

function unwrap<T>(result: ApiResult<T>): T | null {
  if (result.isSuccess) return result.value;
  notify(result.error.message);
  return null;
}

/** 방금 나온 방. 나오기 전에 보낸 상태가 늦게 와도 되돌아가지 않게 한다. */
let left: string | null = null;
/** 난입을 받겠다고 했다. 한 판이 끝나고 부엌으로 돌아오면 다시 연다. */
let opened: { password: string } | null = null;

function receive(room: Room) {
  if (room.id === left) return;
  if (state.room?.id === room.id && room.seq < state.room.seq) return;
  set({ room });
}
function enter(room: Room | null) {
  if (!room) return false;
  left = null;
  receive(room);
  return true;
}

let starting: Promise<void> | null = null;
/** 처음 한 번만 연결한다. 실패했으면 다시 부를 수 있다. */
export function start() {
  starting ??= connect().catch(() => {
    set({ phase: "failed" });
  });
  return starting;
}
export function retry() {
  starting = null;
  set({ phase: "loading" });
  return start();
}

async function connect() {
  const signedIn = await webLogin.finish();
  if (signedIn) unwrap(signedIn);
  if (!(await neo.auth.restoreOrGuest()).isSuccess) return set({ phase: "failed" });
  let me = await neo.get<{ handle: string | null }>("api/board/me");
  if (!me.isSuccess && me.error.status === 401) {
    await neo.auth.loginAsGuest();
    me = await neo.get<{ handle: string | null }>("api/board/me");
  }
  if (!me.isSuccess) return set({ phase: "failed" });
  const providers = await neo.auth.externalProviders();
  set({
    name: me.value.handle,
    providers: providers.isSuccess ? providers.value : [],
    isMember: neo.auth.user?.isGuest === false,
  });
  if (me.value.handle) await join();
  else set({ phase: "name" });
}

async function join() {
  void hub?.stop();
  hub = new NeoRealtimeConnection(neo, "hubs/board", {
    // 끊긴 사람을 서버가 30초 기다린다 — 그 안에 여러 번 해 본다
    reconnectDelaysMs: [0, 1000, 2000, 3000, 5000, 5000, 5000, 5000, 10_000, 30_000, 30_000],
  });
  hub.on<Room>("board.apart", receive);
  hub.on<{ id: string }>("board.apart.closed", ({ id }) => {
    if (state.room?.id === id) set({ room: null });
  });
  hub.on("board.lobby", () => void refresh());
  hub.onKicked(() => {
    set({ phase: "kicked", online: false, room: null });
    notify("다른 창이나 보드게임에서 같은 계정으로 접속했어요.");
  });
  hub.onStateChanged((next) => {
    if (next !== "connected") return set({ online: false });
    void resume();
  });
  hub.onClosed(() => {
    if (state.phase !== "ready") return;
    set({ phase: "failed", online: false, room: null });
    notify("대전 서버와 연결이 끊겼어요.");
  });
  const started = await hub.start();
  if (!started.isSuccess) set({ phase: "failed" });
}

/** (다시) 연결된 뒤: 시계를 맞추고 하던 판을 받아 온다. */
async function resume() {
  if (!hub) return;
  try {
    clockOffset = await hub.measureClock("Now");
    const room = await hub.invoke<Room | null>("ResumeIn", gameId);
    if (room) receive(room);
    else set({ room: null });
    set({ phase: "ready", online: true });
    // 폰을 덮어 둔 사이 서버가 자리를 비웠으면 다시 연다
    if (!room && opened) await openKitchen(opened.password);
  } catch {
    // 끊겼다 — 다시 연결되면 또 부른다
  }
  await refresh();
}

async function refresh() {
  const rivals = await neo.get<Rival[]>(`api/board/rooms?game=${gameId}`);
  if (rivals.isSuccess) set({ rivals: rivals.value });
}

export async function setName(name: string) {
  const saved = unwrap(await neo.put<{ handle: string }>("api/board/me", { handle: name }));
  if (!saved) return false;
  const isFirst = state.name === null;
  set({ name: saved.handle });
  if (isFirst) await join();
  return true;
}
export const signIn = async (provider: string) => unwrap(await webLogin.start(provider));

/** 요리하는 동안 난입을 받는다. */
export async function openKitchen(password: string) {
  const room = await neo.post<Room>("api/board/rooms", {
    game: gameId,
    title: "",
    mode: password ? "password" : "public",
    capacity: 2,
    password,
    invites: [],
  });
  opened = enter(unwrap(room)) ? { password } : null;
}
export async function closeKitchen() {
  opened = null;
  await leave();
}

/** 난입한다. 바로 시작한다. */
export async function breakIn(id: string, password?: string) {
  const joined = enter(unwrap(await neo.post<Room>(`api/board/rooms/${id}/join`, { password })));
  if (!joined) await refresh();
  return joined;
}

export async function again() {
  if (state.room) unwrap(await neo.post<void>(`api/board/rooms/${state.room.id}/again`, {}));
}

/** 방에서 나온다. 겨루는 중이면 진다. */
export async function leave() {
  const id = state.room?.id;
  if (!id) return;
  const result = await neo.post<void>(`api/board/rooms/${id}/leave`, {});
  // 이미 닫힌 방(404)이면 나온 것과 같다
  if (!result.isSuccess && result.error.status !== 404) return void unwrap(result);
  left = id;
  set({ room: null });
  if (opened) await openKitchen(opened.password);
  await refresh();
}

/** 행동 하나. 거절되면 까닭. */
export async function act(action: Record<string, unknown>): Promise<string | null> {
  if (!hub || !state.room) return "연결이 끊겼어요.";
  try {
    return (await hub.invoke<{ error: string | null }>("Act", state.room.id, action)).error;
  } catch {
    return "연결이 끊겼어요. 다시 잇는 중이에요.";
  }
}
