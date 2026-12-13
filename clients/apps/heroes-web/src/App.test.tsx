import { configureNeoClient } from "@neo/client";
import { heroesCatalogs } from "@neo/heroes-api/i18n";
import { NeoI18nProvider } from "@neo/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { App } from "./App";

type Handler = (url: string, init: RequestInit) => { status: number; body?: unknown };

/** 서버 대신 응답하는 가짜 fetch. 경로+메서드로 응답을 고른다. */
function mockServer(routes: Record<string, Handler>) {
  const calls: { url: string; init: RequestInit }[] = [];
  vi.stubGlobal(
    "fetch",
    vi.fn(async (url: string, init: RequestInit) => {
      calls.push({ url, init });
      const key = `${init.method ?? "GET"} ${url.split("?")[0]}`;
      const handler = routes[key];
      const { status, body } = handler
        ? handler(url, init)
        : { status: 404, body: { title: "Not Found", status: 404 } };
      return body === undefined
        ? new Response(null, { status })
        : new Response(JSON.stringify(body), {
            status,
            headers: { "Content-Type": "application/json" },
          });
    }),
  );
  return calls;
}

const unauthorized: Handler = () => ({
  status: 401,
  body: { title: "인증 필요", status: 401, code: "unauthorized" },
});

function renderAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={queryClient}>
      <NeoI18nProvider catalogs={heroesCatalogs} locale="ko" storageKey={null}>
        <MemoryRouter initialEntries={[path]}>
          <App />
        </MemoryRouter>
      </NeoI18nProvider>
    </QueryClientProvider>,
  );
}

beforeEach(() => configureNeoClient({ baseUrl: "", credentials: "include" }));
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
});

describe("heroes web", () => {
  it("lists heroes for anonymous visitors and sends the language", async () => {
    const calls = mockServer({
      "GET /api/account/me": unauthorized,
      "GET /api/heroes": () => ({
        status: 200,
        body: {
          items: [
            {
              id: 1,
              heroName: "Batman",
              firstName: "Bruce",
              lastName: "Wayne",
              comicId: 2,
              comicName: "DC",
              createdAtUtc: "2026-11-30T00:00:00Z",
            },
          ],
          page: 1,
          size: 10,
          totalCount: 1,
          totalPages: 1,
          hasPrevious: false,
          hasNext: false,
        },
      }),
    });

    renderAt("/heroes");

    expect(await screen.findByText("Batman")).toBeTruthy();
    expect(screen.getByText("로그인하면 등록·수정할 수 있습니다.")).toBeTruthy();
    const list = calls.find((c) => c.url.startsWith("/api/heroes"));
    expect(new Headers(list?.init.headers).get("Accept-Language")).toBe("ko");
    expect(list?.init.credentials).toBe("include");
  });

  it("asks for the second factor when the server requires it", async () => {
    const calls = mockServer({
      "GET /api/account/me": unauthorized,
      "POST /api/account/login": () => ({
        status: 401,
        body: { title: "인증 필요", status: 401, code: "account.two_factor_required" },
      }),
      "POST /api/account/login/2fa": () => ({ status: 204 }),
      "GET /api/heroes": () => ({
        status: 200,
        body: {
          items: [],
          page: 1,
          size: 10,
          totalCount: 0,
          totalPages: 0,
          hasPrevious: false,
          hasNext: false,
        },
      }),
    });

    renderAt("/login");
    fireEvent.change(screen.getByLabelText("이메일"), { target: { value: "a@neo.test" } });
    fireEvent.change(screen.getByLabelText("비밀번호"), { target: { value: "Passw0rd!" } });
    fireEvent.click(screen.getByRole("button", { name: "로그인" }));

    const codeInput = await screen.findByLabelText("인증 코드 (6자리)");
    fireEvent.change(codeInput, { target: { value: "123456" } });
    fireEvent.click(screen.getByRole("button", { name: "로그인" }));

    await waitFor(() => expect(calls.some((c) => c.url === "/api/account/login/2fa")).toBe(true));
    const sent = calls.find((c) => c.url === "/api/account/login/2fa");
    expect(JSON.parse(String(sent?.init.body))).toMatchObject({ code: "123456" });
    expect(await screen.findByText("히어로가 없습니다.")).toBeTruthy();
  });

  it("shows server validation errors under the fields", async () => {
    mockServer({
      "GET /api/account/me": () => ({
        status: 200,
        body: { id: "u1", email: "a@neo.test", roles: [], emailConfirmed: true },
      }),
      "GET /api/heroes/comics": () => ({ status: 200, body: [{ id: 1, name: "Marvel" }] }),
      "POST /api/heroes": () => ({
        status: 400,
        body: {
          title: "입력값 오류",
          status: 400,
          errors: { HeroName: ["히어로 이름을 입력하세요."] },
        },
      }),
    });

    renderAt("/heroes/new");
    fireEvent.click(await screen.findByRole("button", { name: "저장" }));

    expect(await screen.findByText("히어로 이름을 입력하세요.")).toBeTruthy();
  });
});
