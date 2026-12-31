import { t } from "./text";

/**
 * 어느 서버에 붙을지. 웹(설치한 웹앱 포함)은 화면을 내준 서버, 포장 앱(clients/apps/board-app)은 설정 파일 config.json 의 server:
 *   1. 기기의 파일 — 안드로이드 Android/data/<앱>/files/config.json, iOS 파일 앱의 앱 폴더. 화면에서 주소를 바꾸면 여기에 쓴다.
 *      기본값이 다른 새 앱을 덮어 깔면 한 번 비운다 — 옛 서버에 남아 있지 않게
 *   2. 앱에 담긴 기본값 — clients/apps/board-app/config.json
 *   3. 둘 다 비었으면 화면에서 묻는다
 */
interface Bridge {
  isNativePlatform(): boolean;
  getPlatform(): string;
  nativePromise<T>(plugin: string, method: string, options: object): Promise<T>;
  nativeCallback<T>(
    plugin: string,
    method: string,
    options: object,
    callback: (value: T) => void,
  ): void;
}

declare global {
  interface Window {
    Capacitor?: Bridge;
  }
}

const app = window.Capacitor?.isNativePlatform() ? window.Capacitor : null;
export const isApp = app !== null;

/** 앱 소셜 로그인이 돌아오는 주소. 서버의 Neo:Identity:MobileRedirectUris · AndroidManifest.xml · Info.plist 와 같아야 한다. */
export const APP_RETURN = "neo-board://auth";

/** 앱: 폰의 브라우저를 앱 위에 연다. */
export const openBrowser = (url: string) => app?.nativePromise("Browser", "open", { url });

/** 앱: 폰의 브라우저에서 앱 주소로 돌아오면 부른다. 그사이 앱이 꺼졌으면 그 주소로 새로 켜진다. */
export function onAppReturn(returned: (url: string) => void) {
  app?.nativeCallback<{ url: string }>(
    "App",
    "addListener",
    { eventName: "appUrlOpen" },
    ({ url }) => {
      // iOS 는 브라우저 화면이 저절로 닫히지 않는다 (Android 에는 닫기가 없다)
      if (app.getPlatform() === "ios") void app.nativePromise("Browser", "close", {});
      returned(url);
    },
  );
}

/** 앱: 앱을 켠 주소. 보통은 없다. */
export const launchUrl = async () =>
  (
    await app?.nativePromise<{ url?: string } | undefined>("App", "getLaunchUrl", {}).catch(() => {
      // 옛 앱에는 이 기능이 없다
    })
  )?.url;

const file = {
  path: "config.json",
  directory: app?.getPlatform() === "android" ? "EXTERNAL" : "DOCUMENTS",
  encoding: "utf8",
};

/** 마지막으로 켰을 때 앱에 담겨 있던 기본값 (localStorage) */
const BUILT_IN = "neo.board.builtInServer";

/** 설정 파일의 server 값. 비었거나 잘못됐으면 null. */
export function readServer(json: string): string | null {
  try {
    const { server } = JSON.parse(json) as { server?: unknown };
    return typeof server === "string" ? normalizeServer(server) : null;
  } catch {
    return null;
  }
}

const writeServer = (bridge: Bridge, server: string) =>
  bridge.nativePromise("Filesystem", "writeFile", {
    ...file,
    data: `${JSON.stringify({ server }, null, 2)}\n`,
  });

async function loadServer(bridge: Bridge): Promise<string | null> {
  const builtIn = await fetch("/config.json")
    .then((r) => r.text())
    .then(readServer)
    .catch(() => null);
  if (builtIn && window.localStorage.getItem(BUILT_IN) !== builtIn) {
    await writeServer(bridge, "").catch(() => {});
    window.localStorage.setItem(BUILT_IN, builtIn);
    return builtIn;
  }
  const saved = await bridge
    .nativePromise<{ data: string }>("Filesystem", "readFile", file)
    .then(({ data }) => readServer(data))
    .catch(async () => {
      // 처음 켰다 — 사람이 찾아 고칠 수 있게 빈 파일을 만들어 둔다 (비어 있으면 기본값을 쓴다)
      await writeServer(bridge, "").catch(() => {});
      return null;
    });
  return saved ?? builtIn;
}

/** 사람이 적은 주소 → 출처(http://192.168.0.10:5230). 앞을 안 적으면 IP · 이름만 있는 주소는 http, 도메인은 https. */
export function normalizeServer(text: string): string | null {
  const value = text.trim();
  if (!value) return null;
  const local = /^(localhost|[\d.]+|\[[\da-f:]+\]|[^./:]+)(:|\/|$)/i.test(value);
  const full = /^[a-z]+:\/\//i.test(value) ? value : `${local ? "http" : "https"}://${value}`;
  try {
    const url = new URL(full);
    return url.protocol === "http:" || url.protocol === "https:" ? url.origin : null;
  } catch {
    return null;
  }
}

/** 보드게임 서버가 맞는지 물어본다: 로그인 전이라 401 이 정답. */
export async function checkServer(origin: string): Promise<boolean> {
  try {
    const response = await fetch(`${origin}/api/board/games`, {
      signal: AbortSignal.timeout(10_000),
    });
    return response.status === 401;
  } catch (e) {
    console.warn(t("room_server.health_failed"), origin, String(e));
    return false;
  }
}

/** 주소를 기기의 config.json 에 쓰고 처음부터 다시 연다. */
export async function saveServer(origin: string) {
  if (app) await writeServer(app, origin);
  window.location.reload();
}

export const serverUrl: string | null = app ? await loadServer(app) : window.location.origin;
