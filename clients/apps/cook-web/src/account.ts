/**
 * 계정과 저장. 보드게임 서버(samples/Board)의 계정으로 로그인하고, 부엌을 그 계정에 둔다.
 * 소셜 로그인이 설정되지 않은 서버(PC 에서 개발할 때)에서는 이 브라우저의 손님 계정으로 한다.
 */
import { savedValue } from "@neo/app/play";
import {
  CloudSave,
  createWebLogin,
  type ExternalProviderDto,
  NeoClient,
  StorageDeviceCredentialStore,
  StorageTokenStore,
} from "@neo/game-client";
import { useSyncExternalStore } from "react";
import { foundDishes, type Game, newGame, readFirstGame, readGame, settle } from "./game";
import { sounds } from "./sound";
import { locale, t } from "./text";

/** 서버 없이 혼자 하기만 보여 주는 미리보기 빌드: VITE_NO_ACCOUNT=1. 이 브라우저에만 저장한다. */
const noAccount = Boolean(import.meta.env.VITE_NO_ACCOUNT);

/** 계정에 두는 것. 별명과 대전 전적은 서버가 따로 갖고 있다. */
export interface Kitchen {
  game: Game;
  muted: boolean;
}
function readKitchen(raw: unknown): Kitchen | null {
  const kept = raw as Kitchen | null;
  const game = readGame(kept?.game);
  return game && { game, muted: kept?.muted === true };
}

export interface Account {
  /** loading: 확인하는 중. out: 로그인해야 한다. outdated: 이 화면이 모르는 새 저장이다. */
  phase: "loading" | "failed" | "outdated" | "out" | "in";
  providers: ExternalProviderDto[];
  /** 로그인하지 않고 하던 부엌이 이 브라우저에 있다. */
  hasOld: boolean;
  /** 로그인한 이름. 손님이면 null. */
  name: string | null;
  /** 이만큼 바뀌었다 — 부엌을 통째로 새로 그린다 (다른 기기에서 이어 했거나 골랐다). */
  round: number;
  notice: string;
}

// 한 브라우저에서 여러 명으로 시험할 때: ?profile=이름 마다 다른 계정 (보드게임과 같다)
const profile = new URLSearchParams(window.location.search).get("profile");
const suffix = profile ? `.${profile}` : "";

export const neo = new NeoClient({
  baseUrl: window.location.origin,
  language: locale,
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

/** 로그인이 없던 때의 저장. 계정으로 옮긴 뒤에도 지우지 않고, 옮겼다는 표시만 한다. */
const old = savedValue("neo-cook-game-2", readGame);
const oldest = savedValue("neo-cook-game", readFirstGame);
const moved = savedValue("neo-cook-moved", (raw) => (raw === true ? true : null));
function oldKitchen(): Kitchen | null {
  if (moved.load()) return null;
  const game = old.load() ?? oldest.load();
  return game && !isFresh(game) ? { game, muted: sounds.isMuted() } : null;
}
/** 아직 아무 요리도 만들지 않았다. */
const isFresh = (game: Game) => foundDishes(game) === 0 && game.coins === 0;

let state: Account = {
  phase: "loading",
  providers: [],
  hasOld: false,
  name: null,
  round: 0,
  notice: "",
};
const listeners = new Set<() => void>();
function subscribe(listener: () => void) {
  listeners.add(listener);
  return () => listeners.delete(listener);
}
function set(change: Partial<Account>) {
  state = { ...state, ...change };
  for (const listener of listeners) listener();
}
export const useAccount = () => useSyncExternalStore(subscribe, () => state);

let cloud: CloudSave<Kitchen> | null = null;
let kitchen: Kitchen = { game: newGame(), muted: false };
/** 지금 이어 할 판. */
export const currentGame = () => settle(kitchen.game);

function use(next: Kitchen) {
  kitchen = next;
  sounds.setMuted(next.muted);
}

/** 계정에 다 저장했는지, 두 군데서 따로 한 것이 있는지. */
export function useSaving() {
  return useSyncExternalStore(
    (listener) => cloud?.subscribe(listener) ?? (() => {}),
    () => cloud?.state ?? null,
  );
}

export function retry() {
  if (state.phase === "outdated") window.location.reload();
  else void start();
}
export async function start() {
  set({ phase: "loading", notice: "" });
  if (noAccount) {
    use({ game: old.load() ?? oldest.load() ?? newGame(), muted: sounds.isMuted() });
    return set({ phase: "in" });
  }
  try {
    const returned = await webLogin.finish();
    if (returned && !returned.isSuccess) set({ notice: returned.error.message });
    if ((await neo.auth.restore()) && !neo.auth.user?.isGuest) return await open();
    await askLogin();
  } catch {
    set({ phase: "failed" });
  }
}

async function askLogin(): Promise<void> {
  const providers = await neo.auth.externalProviders();
  if (!providers.isSuccess) return set({ phase: "failed" });
  if (providers.value.length > 0)
    return set({ phase: "out", providers: providers.value, hasOld: oldKitchen() !== null });
  if ((await neo.auth.restoreOrGuest()).isSuccess) return await open();
  set({ phase: "failed" });
}

async function open(): Promise<void> {
  const { user } = neo.auth;
  if (!user) return await askLogin();
  const save = new CloudSave<Kitchen>(neo, {
    slot: "cook",
    key: `neo-cook-kitchen.${user.id}`,
    read: readKitchen,
  });
  const opened = await save.open(oldKitchen());
  // 저장을 읽다가 로그인이 끝난 것을 알았다
  if (!neo.auth.isSignedIn) return await askLogin();
  if (!opened.ok) return set({ phase: opened.reason === "network" ? "failed" : "outdated" });
  cloud = save;
  save.onReplaced((next) => {
    use(next);
    set({ round: state.round + 1 });
  });
  const { conflict } = save.state;
  if (conflict && isFresh(conflict.theirs.game)) save.keep("mine");
  use(opened.value ?? { game: newGame(), muted: sounds.isMuted() });
  set({ name: user.isGuest ? null : user.displayName || user.email || t("account.title") });
  // 겹쳤으면 고른 뒤에 (choose)
  if (!save.state.conflict) moved.save(true);
  set({ phase: "in", round: state.round + 1 });
}

/** 두 부엌 가운데 하나로 이어 한다. */
export function choose(which: "mine" | "theirs") {
  cloud?.keep(which);
  moved.save(true);
}

export function keepGame(game: Game) {
  kitchen = { ...kitchen, game };
  if (noAccount) old.save(game);
  else cloud?.save(kitchen);
}
export function setMuted(muted: boolean) {
  use({ ...kitchen, muted });
  cloud?.save(kitchen);
}

export async function signIn(provider: string) {
  set({ notice: "" });
  const started = await webLogin.start(provider);
  if (!started.isSuccess) set({ notice: started.error.message });
}
/** 다 보내고 나간다. 보내지 못한 것은 이 기기에 남아, 다시 로그인하면 이어진다. */
export async function signOut() {
  await cloud?.flush();
  await neo.auth.logout();
  window.location.reload();
}

neo.auth.onSessionEnded((reason) => {
  if (reason !== "expired" || state.phase === "loading") return;
  cloud?.close();
  cloud = null;
  set({ notice: t("login.ended") });
  void askLogin();
});
document.addEventListener("visibilitychange", () => {
  if (document.hidden) void cloud?.flush();
  else void cloud?.refresh();
});
