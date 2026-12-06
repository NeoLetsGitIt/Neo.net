import { configureNeoClient } from "@neo/client";
import { NeoI18nProvider } from "@neo/react";
import { wideWorldImportersCatalogs } from "@neo/wideworldimporters-api/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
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
      const handler = routes[`${init.method ?? "GET"} ${url.split("?")[0]}`];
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

const lookups = {
  suppliers: [
    { id: 4, name: "Fabrikam, Inc." },
    { id: 12, name: "The Phone Company" },
  ],
  colors: [{ id: 3, name: "Black" }],
};
const signedIn: Handler = () => ({
  status: 200,
  body: { id: "u1", email: "a@neo.test", roles: [], emailConfirmed: true },
});

function renderAt(path: string) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={queryClient}>
      <NeoI18nProvider catalogs={wideWorldImportersCatalogs} locale="ko" storageKey={null}>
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

describe("wideworldimporters web", () => {
  it("filters stock items by supplier through the address", async () => {
    const calls = mockServer({
      "GET /api/account/me": () => ({ status: 401, body: { title: "인증 필요", status: 401 } }),
      "GET /api/stock-items/lookups": () => ({ status: 200, body: lookups }),
      "GET /api/stock-items": () => ({
        status: 200,
        body: {
          items: [
            {
              id: 1,
              name: "USB missile launcher (Green)",
              supplierId: 12,
              supplierName: "The Phone Company",
              leadTimeDays: 14,
              quantityPerOuter: 1,
              isChillerStock: false,
              taxRate: 15,
              unitPrice: 25,
              recommendedRetailPrice: 37.38,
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

    renderAt("/stock-items?supplier=12");

    expect(await screen.findByText("USB missile launcher (Green)")).toBeTruthy();
    expect(screen.getByText("로그인하면 등록·수정할 수 있습니다.")).toBeTruthy();
    const list = calls.find((c) => c.url.startsWith("/api/stock-items?"));
    expect(list?.url).toContain("supplierId=12");
  });

  it("shows server validation errors under the fields", async () => {
    mockServer({
      "GET /api/account/me": signedIn,
      "GET /api/stock-items/lookups": () => ({ status: 200, body: lookups }),
      "POST /api/stock-items": () => ({
        status: 400,
        body: {
          title: "입력값 오류",
          status: 400,
          errors: { SupplierId: ["공급업체를 선택하세요."] },
        },
      }),
    });

    renderAt("/stock-items/new");
    fireEvent.click(await screen.findByRole("button", { name: "저장" }));

    expect(await screen.findByText("공급업체를 선택하세요.")).toBeTruthy();
  });

  it("explains why an item with history can't be deleted", async () => {
    vi.stubGlobal("confirm", () => true);
    mockServer({
      "GET /api/account/me": signedIn,
      "GET /api/stock-items/lookups": () => ({ status: 200, body: lookups }),
      "GET /api/stock-items/1": () => ({
        status: 200,
        body: {
          id: 1,
          name: "USB missile launcher (Green)",
          supplierId: 12,
          leadTimeDays: 14,
          quantityPerOuter: 1,
          isChillerStock: false,
          taxRate: 15,
          unitPrice: 25,
        },
      }),
      "DELETE /api/stock-items/1": () => ({
        status: 409,
        body: {
          title: "충돌",
          status: 409,
          code: "stock_item.in_use",
          detail:
            "'USB missile launcher (Green)' 은(는) Sales.OrderLines 에서 쓰고 있어 삭제할 수 없습니다.",
        },
      }),
    });

    renderAt("/stock-items/1");
    fireEvent.click(await screen.findByRole("button", { name: "삭제" }));

    expect(await screen.findByText(/Sales.OrderLines 에서 쓰고 있어/)).toBeTruthy();
  });
});
