import type { NeoClient } from "./client";

/**
 * orval(httpClient: "fetch") 의 custom mutator — 생성 함수가 이 클라이언트의 세션 · 갱신 · 오류 처리를 탄다.
 * 실패하면 ApiException (error: ApiError) 을 던진다 (orval 함수는 성공 값만 돌려주므로).
 *
 * @example
 * // src/fetcher.ts (orval.config.ts 의 override.mutator 가 가리키는 파일)
 * export const gameFetch = createNeoMutator(() => neo);
 */
export function createNeoMutator(client: NeoClient | (() => NeoClient)) {
  const resolve = typeof client === "function" ? client : () => client;
  return async <T>(url: string, init: RequestInit = {}): Promise<T> => {
    const neo = resolve();
    const headers: Record<string, string> = {};
    new Headers(init.headers).forEach((value, name) => {
      if (name !== "content-type" && name !== "accept") headers[name] = value;
    });
    const body = typeof init.body === "string" ? (JSON.parse(init.body) as unknown) : undefined;
    return neo.fetchOrThrow<T>(init.method ?? "GET", url, body, {
      headers,
      signal: init.signal ?? undefined,
    });
  };
}
