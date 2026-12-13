import { adventureWorksCatalogs } from "@neo/adventureworks-api/i18n";
import { configureNeoClient } from "@neo/client";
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
      <NeoI18nProvider catalogs={adventureWorksCatalogs} locale="ko" storageKey={null}>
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

describe("adventureworks web", () => {
  it("lists products for anonymous visitors and sends the language", async () => {
    const calls = mockServer({
      "GET /api/account/me": unauthorized,
      "GET /api/products/categories": () => ({ status: 200, body: [] }),
      "GET /api/products": () => ({
        status: 200,
        body: {
          items: [
            {
              id: 680,
              name: "HL Road Frame - Black, 58",
              productNumber: "FR-R92B-58",
              productSubcategoryId: 14,
              subcategoryName: "Road Frames",
              categoryName: "Components",
              standardCost: 1059.31,
              listPrice: 1431.5,
              safetyStockLevel: 500,
              reorderPoint: 375,
              sellStartDate: "2008-04-30T00:00:00",
              modifiedDate: "2014-02-08T10:01:36.827",
            },
          ],
          page: 1,
          size: 15,
          totalCount: 1,
          totalPages: 1,
          hasPrevious: false,
          hasNext: false,
        },
      }),
    });

    renderAt("/products");

    expect(await screen.findByText("HL Road Frame - Black, 58")).toBeTruthy();
    expect(screen.getByText("$1,431.50")).toBeTruthy();
    expect(screen.getByText("로그인하면 등록·수정할 수 있습니다.")).toBeTruthy();
    const list = calls.find((c) => c.url.startsWith("/api/products?"));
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
      "GET /api/products/categories": () => ({ status: 200, body: [] }),
      "GET /api/products": () => ({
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
    expect(await screen.findByText("제품이 없습니다.")).toBeTruthy();
  });

  it("shows server validation errors under the fields", async () => {
    mockServer({
      "GET /api/account/me": () => ({
        status: 200,
        body: { id: "u1", email: "a@neo.test", roles: [], emailConfirmed: true },
      }),
      "GET /api/products/categories": () => ({
        status: 200,
        body: [{ id: 2, name: "Components", subcategories: [{ id: 14, name: "Road Frames" }] }],
      }),
      "POST /api/products": () => ({
        status: 400,
        body: {
          title: "입력값 오류",
          status: 400,
          errors: { ProductNumber: ["제품 번호를 입력하세요."] },
        },
      }),
    });

    renderAt("/products/new");
    fireEvent.click(await screen.findByRole("button", { name: "저장" }));

    expect(await screen.findByText("제품 번호를 입력하세요.")).toBeTruthy();
  });
});

describe("adventureworks product actions", () => {
  it("shows why an existing product can't be deleted", async () => {
    vi.stubGlobal("confirm", () => true);
    mockServer({
      "GET /api/account/me": () => ({
        status: 200,
        body: { id: "u1", email: "a@neo.test", roles: [], emailConfirmed: true },
      }),
      "GET /api/products/categories": () => ({ status: 200, body: [] }),
      "GET /api/products/680": () => ({
        status: 200,
        body: {
          id: 680,
          name: "HL Road Frame - Black, 58",
          productNumber: "FR-R92B-58",
          productSubcategoryId: 14,
          subcategoryName: "Road Frames",
          categoryName: "Components",
          standardCost: 1059.31,
          listPrice: 1431.5,
          safetyStockLevel: 500,
          reorderPoint: 375,
          sellStartDate: "2008-04-30T00:00:00",
          modifiedDate: "2014-02-08T10:01:36.827",
        },
      }),
      "DELETE /api/products/680": () => ({
        status: 409,
        body: {
          title: "충돌",
          status: 409,
          code: "product.in_use",
          detail:
            "'HL Road Frame - Black, 58' 은(는) Sales.SalesOrderDetail 에서 쓰고 있어 삭제할 수 없습니다.",
        },
      }),
    });

    renderAt("/products/680");
    fireEvent.click(await screen.findByRole("button", { name: "삭제" }));

    expect(await screen.findByText(/Sales.SalesOrderDetail 에서 쓰고 있어/)).toBeTruthy();
    expect(screen.getByRole("button", { name: "판매 중단" })).toBeTruthy();
  });
});
