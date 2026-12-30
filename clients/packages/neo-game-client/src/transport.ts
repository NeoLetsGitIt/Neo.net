/**
 * HTTP 전송 계층. 기본은 fetch, fetch 가 없으면 XMLHttpRequest (Cocos Creator 네이티브(JSB) 는 XHR 만 있는 경우가 있다).
 * 테스트 · 프록시 · 엔진 고유 HTTP 는 NeoClientOptions.transport 로 바꾼다.
 */

export interface TransportRequest {
  method: string;
  /** 절대 주소. */
  url: string;
  headers: Record<string, string>;
  /** JSON 문자열 (없으면 본문 없음). */
  body?: string;
  /** 이 시간이 지나면 TransportTimeoutError. */
  timeoutMs: number;
  /** 같은 출처면 쿠키를 주고받는다 (기본은 쓰지 않음 — 웹의 소셜 로그인 시작만 필요하다). */
  cookies?: boolean;
  /** 호출자의 취소 — 취소되면 AbortError 를 던진다. */
  signal?: AbortSignal;
}

export interface TransportResponse {
  status: number;
  /** 헤더 (이름 대소문자 무시). */
  header(name: string): string | null;
  body: string;
}

/** 요청을 보내고 응답을 돌려준다. 응답이 없으면 던진다: 시간 초과 TransportTimeoutError, 취소 AbortError, 그 밖은 네트워크 오류. */
export type NeoTransport = (request: TransportRequest) => Promise<TransportResponse>;

export class TransportTimeoutError extends Error {
  constructor() {
    super("timeout");
    this.name = "TransportTimeoutError";
  }
}

export function abortError(): Error {
  const error = new Error("The operation was aborted.");
  error.name = "AbortError";
  return error;
}

export function isAbortError(error: unknown): boolean {
  return error instanceof Error && error.name === "AbortError";
}

/** fetch 전송 (브라우저 · Node 18+ · Cocos 웹). */
export function fetchTransport(
  fetchImpl: typeof fetch = (...args) => globalThis.fetch(...args),
): NeoTransport {
  return async (request) => {
    if (request.signal?.aborted) throw abortError();
    const controller = new AbortController();
    let timedOut = false;
    const timer = setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, request.timeoutMs);
    const onAbort = () => controller.abort();
    request.signal?.addEventListener("abort", onAbort);
    try {
      const response = await fetchImpl(request.url, {
        method: request.method,
        headers: request.headers,
        body: request.body,
        signal: controller.signal,
        // 쿠키를 쓰지 않는다 — 토큰만 (게임 · 앱). 같은 출처 웹이어도 Authorization 헤더로 인증한다
        credentials: request.cookies ? "same-origin" : "omit",
      });
      const body = await response.text();
      return { status: response.status, header: (name) => response.headers.get(name), body };
    } catch (error) {
      if (timedOut) throw new TransportTimeoutError();
      if (request.signal?.aborted) throw abortError();
      throw error;
    } finally {
      clearTimeout(timer);
      request.signal?.removeEventListener("abort", onAbort);
    }
  };
}

/** XMLHttpRequest 전송 (fetch 가 없는 런타임 — Cocos 네이티브 등). */
export function xhrTransport(
  create: () => XMLHttpRequest = () => new XMLHttpRequest(),
): NeoTransport {
  return (request) =>
    new Promise<TransportResponse>((resolve, reject) => {
      if (request.signal?.aborted) {
        reject(abortError());
        return;
      }
      const xhr = create();
      xhr.open(request.method, request.url, true);
      xhr.timeout = request.timeoutMs;
      for (const [name, value] of Object.entries(request.headers))
        xhr.setRequestHeader(name, value);
      const onAbort = () => xhr.abort();
      request.signal?.addEventListener("abort", onAbort);
      const done = () => request.signal?.removeEventListener("abort", onAbort);
      xhr.onload = () => {
        done();
        resolve({
          status: xhr.status,
          header: (name) => xhr.getResponseHeader(name),
          body: xhr.responseText ?? "",
        });
      };
      xhr.ontimeout = () => {
        done();
        reject(new TransportTimeoutError());
      };
      xhr.onabort = () => {
        done();
        reject(abortError());
      };
      xhr.onerror = () => {
        done();
        reject(new Error("network error"));
      };
      xhr.send(request.body ?? null);
    });
}

/** 런타임에 있는 것을 고른다: fetch → XMLHttpRequest. */
export function defaultTransport(): NeoTransport {
  if (typeof globalThis.fetch === "function") return fetchTransport();
  if (typeof globalThis.XMLHttpRequest === "function") return xhrTransport();
  throw new Error(
    "fetch · XMLHttpRequest 가 없는 런타임입니다. NeoClientOptions.transport 로 전송 계층을 넣으세요.",
  );
}
