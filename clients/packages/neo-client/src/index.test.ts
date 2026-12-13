import { afterEach, describe, expect, it, vi } from "vitest";
import { ApiError, configureNeoClient, ifMatch, isVersionMismatch, neoFetch } from "./index";

function respond(status: number, body?: unknown, contentType = "application/json") {
  return vi.fn(async (_url: string, _init: RequestInit) =>
    body === undefined
      ? new Response(null, { status })
      : new Response(JSON.stringify(body), { status, headers: { "Content-Type": contentType } }),
  );
}

afterEach(() => {
  vi.unstubAllGlobals();
  configureNeoClient({
    baseUrl: "",
    credentials: "include",
    getToken: undefined,
    getLanguage: undefined,
    onUnauthorized: undefined,
  });
});

describe("neoFetch", () => {
  it("sends cookies, language and JSON headers on the web", async () => {
    const fetchMock = respond(200, { id: 1 });
    vi.stubGlobal("fetch", fetchMock);
    configureNeoClient({ getLanguage: () => "en" });

    const result = await neoFetch<{ id: number }>("/api/heroes/1", { method: "POST", body: "{}" });

    expect(result).toEqual({ id: 1 });
    const [url, init] = fetchMock.mock.calls[0] ?? [];
    const headers = new Headers(init?.headers);
    expect(url).toBe("/api/heroes/1");
    expect(init?.credentials).toBe("include");
    expect(headers.get("Accept-Language")).toBe("en");
    expect(headers.get("Content-Type")).toBe("application/json");
    expect(headers.has("Authorization")).toBe(false);
  });

  it("adds the bearer token and base URL for mobile", async () => {
    const fetchMock = respond(204);
    vi.stubGlobal("fetch", fetchMock);
    configureNeoClient({
      baseUrl: "http://10.0.2.2:5190/",
      credentials: "omit",
      getToken: async () => "jwt-1",
    });

    expect(await neoFetch("/api/heroes/1", { method: "DELETE" })).toBeUndefined();

    const [url, init] = fetchMock.mock.calls[0] ?? [];
    expect(url).toBe("http://10.0.2.2:5190/api/heroes/1");
    expect(new Headers(init?.headers).get("Authorization")).toBe("Bearer jwt-1");
  });

  it("turns ProblemDetails into ApiError with camelCase field errors", async () => {
    vi.stubGlobal(
      "fetch",
      respond(
        400,
        {
          title: "입력값 오류",
          status: 400,
          code: "validation",
          errors: { HeroName: ["히어로 이름은 필수입니다."], ComicId: ["출판사를 선택하세요."] },
        },
        "application/problem+json",
      ),
    );

    const error = await neoFetch("/api/heroes", { method: "POST", body: "{}" }).catch(
      (e: unknown) => e,
    );

    if (!(error instanceof ApiError)) throw new Error("ApiError expected");
    expect(error.status).toBe(400);
    expect(error.code).toBe("validation");
    expect(error.fieldErrors()).toEqual({
      heroName: "히어로 이름은 필수입니다.",
      comicId: "출판사를 선택하세요.",
    });
  });

  it("notifies on 401", async () => {
    vi.stubGlobal("fetch", respond(401, { title: "인증 필요", status: 401, code: "unauthorized" }));
    const onUnauthorized = vi.fn();
    configureNeoClient({ onUnauthorized });

    await expect(neoFetch("/api/account/me")).rejects.toThrow("인증 필요");
    expect(onUnauthorized).toHaveBeenCalledOnce();
  });

  it("formats If-Match and detects 412", async () => {
    expect(ifMatch(7)).toBe('"7"');
    vi.stubGlobal(
      "fetch",
      respond(
        412,
        { title: "버전 불일치", status: 412, code: "version_mismatch" },
        "application/problem+json",
      ),
    );

    const error = await neoFetch("/api/notes/1", {
      method: "PUT",
      headers: { "If-Match": ifMatch(1) },
    }).catch((e: unknown) => e);

    expect(isVersionMismatch(error)).toBe(true);
  });
});
