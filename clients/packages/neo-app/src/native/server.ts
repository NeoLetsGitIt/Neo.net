import { Capacitor } from "@capacitor/core";
import { ApiError, configureNeoClient, neoFetchAnonymous } from "@neo/client";

/**
 * 같은 화면을 웹(서버가 준 페이지, 쿠키 로그인)과 폰 앱(앱 안의 페이지, 서버 주소 + 토큰)에서 함께 쓴다.
 * 앱의 서버 주소는 사용자가 바꿀 수 있다 — 집 PC의 주소는 달라지기 때문이다.
 */
export const isApp = Capacitor.isNativePlatform();

const SERVER = "neo.server";
const TOKEN = "neo.token";

export const serverUrl = () => (isApp ? (localStorage.getItem(SERVER) ?? "") : "");

/** "192.168.0.10:5220" 처럼 적어도 받는다. 주소가 아니면 undefined. */
export function parseServer(text: string): string | undefined {
  const value = text.trim();
  if (!value) return undefined;
  try {
    const url = new URL(/^https?:\/\//i.test(value) ? value : `http://${value}`);
    return url.origin;
  } catch {
    return undefined;
  }
}

export function connect() {
  configureNeoClient({
    baseUrl: serverUrl(),
    credentials: isApp ? "omit" : "include",
    getToken: () => (isApp ? localStorage.getItem(TOKEN) : null),
  });
}

/** 서버의 MapNeoSharedPassword(Neo.Web) 에 비밀번호를 보낸다. 웹은 쿠키, 앱은 토큰으로 이 기기에 남는다. */
export async function login(password: string, server?: string, path = "/api/login") {
  if (isApp && server !== undefined && server !== serverUrl()) {
    localStorage.setItem(SERVER, server);
    localStorage.removeItem(TOKEN);
  }
  connect();
  const answer = await neoFetchAnonymous<{ accessToken: string } | undefined>(path, {
    method: "POST",
    headers: { "Content-Type": "application/json" },
    body: JSON.stringify({ password, token: isApp }),
  });
  if (isApp && answer) localStorage.setItem(TOKEN, answer.accessToken);
}

/** 로그인이 필요한 서버의 그림. <img src> 는 토큰을 못 보내므로 받아서 data 주소로 바꾼다. */
export async function fetchImage(path: string): Promise<string> {
  const token = isApp ? localStorage.getItem(TOKEN) : null;
  const response = await fetch(serverUrl() + path, {
    credentials: isApp ? "omit" : "include",
    headers: token ? { Authorization: `Bearer ${token}` } : {},
  });
  if (!response.ok) throw new ApiError(response.status, {});
  const blob = await response.blob();
  return new Promise((resolve, reject) => {
    const reader = new FileReader();
    reader.onload = () => resolve(String(reader.result));
    reader.onerror = () => reject(reader.error);
    reader.readAsDataURL(blob);
  });
}
