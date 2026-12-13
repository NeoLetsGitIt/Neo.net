import { ApiError, configureNeoClient, getNeoClientConfig } from "@neo/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, renderHook } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import {
  NeoI18nProvider,
  pageWindow,
  queryKeyStartsWith,
  retryUnlessUnauthorized,
  useNeoI18n,
  useServerErrors,
} from "./index";

const catalogs = {
  ko: { "app.hello": "안녕 {0}" },
  en: { "app.hello": "Hello {0}" },
};

function i18nWrapper(props: { locale?: string; storageKey?: string | null } = {}) {
  return ({ children }: { children: ReactNode }) => (
    <NeoI18nProvider catalogs={catalogs} preferred={["ko"]} storageKey={null} {...props}>
      {children}
    </NeoI18nProvider>
  );
}

const validation = new ApiError(400, {
  title: "입력값 오류",
  status: 400,
  errors: { HeroName: ["히어로 이름을 입력하세요."], ComicId: ["출판사를 고르세요."] },
});
const duplicate = new ApiError(409, {
  title: "충돌",
  detail: "이미 있는 이름입니다.",
  status: 409,
  code: "hero.duplicate_name",
});

afterEach(() => {
  cleanup();
  localStorage.clear();
  configureNeoClient({ getLanguage: undefined });
});

describe("useServerErrors", () => {
  it("puts validation errors under fields and nothing on top", () => {
    const { result } = renderHook(() => useServerErrors(), { wrapper: i18nWrapper() });
    act(() => result.current.capture(validation));

    expect(result.current.field("heroName")).toBe("히어로 이름을 입력하세요.");
    expect(result.current.field("comicId")).toBe("출판사를 고르세요.");
    expect(result.current.message).toBeUndefined();
    expect(result.current.hasErrors).toBe(true);
  });

  it("shows a non-field failure as one message", () => {
    const { result } = renderHook(() => useServerErrors(), { wrapper: i18nWrapper() });
    act(() => result.current.capture(duplicate));

    expect(result.current.message).toBe("이미 있는 이름입니다.");
    expect(result.current.fields).toEqual({});
    expect((result.current.error as ApiError).code).toBe("hero.duplicate_name");
  });

  it("turns network failures into the framework message in the current language", () => {
    const { result } = renderHook(() => useServerErrors(), {
      wrapper: i18nWrapper({ locale: "en" }),
    });
    act(() => result.current.capture(new TypeError("Failed to fetch")));

    expect(result.current.message).toBe("Cannot reach the server. Please try again later.");
  });

  it("reloads on a version mismatch and says so", () => {
    let reloaded = 0;
    const stale = new ApiError(412, {
      title: "버전 불일치",
      status: 412,
      code: "version_mismatch",
    });
    const { result } = renderHook(() => useServerErrors({ onVersionMismatch: () => reloaded++ }), {
      wrapper: i18nWrapper(),
    });
    act(() => result.current.capture(stale));

    expect(reloaded).toBe(1);
    expect(result.current.message).toBe(
      "다른 곳에서 먼저 바뀌었습니다. 최신 내용을 불러왔으니 다시 시도해 주세요.",
    );
    expect((result.current.error as ApiError).status).toBe(412);

    // 다른 오류는 그대로
    act(() => result.current.capture(duplicate));
    expect(reloaded).toBe(1);
    expect(result.current.message).toBe("이미 있는 이름입니다.");
  });

  it("works without a provider and honours an explicit fallback", () => {
    const { result } = renderHook(() => useServerErrors({ fallback: "API 서버를 켜세요" }));
    act(() => result.current.capture(new Error("boom")));
    expect(result.current.message).toBe("API 서버를 켜세요");
  });

  it("clears one field when the user edits it, and everything on clear", () => {
    const { result } = renderHook(() => useServerErrors(), { wrapper: i18nWrapper() });
    act(() => result.current.capture(validation));
    act(() => result.current.clearField("heroName"));

    expect(result.current.field("heroName")).toBeUndefined();
    expect(result.current.field("comicId")).toBe("출판사를 고르세요.");

    act(() => result.current.handlers.onMutate());
    expect(result.current.hasErrors).toBe(false);
  });

  it("shows a message that did not come from the server", () => {
    const { result } = renderHook(() => useServerErrors(), { wrapper: i18nWrapper() });
    act(() => result.current.capture(validation));
    act(() => result.current.show("로그인을 취소했습니다."));
    expect(result.current.message).toBe("로그인을 취소했습니다.");
    expect(result.current.fields).toEqual({});
  });

  it("lets the screen intercept an error code instead of showing it", () => {
    const seen: string[] = [];
    const { result } = renderHook(
      () =>
        useServerErrors({
          intercept: (e) => {
            if (e.code !== "hero.duplicate_name") return false;
            seen.push(e.code);
            return true;
          },
        }),
      { wrapper: i18nWrapper() },
    );
    act(() => result.current.handlers.onError(duplicate));

    expect(seen).toEqual(["hero.duplicate_name"]);
    expect(result.current.hasErrors).toBe(false);
  });
});

describe("NeoI18nProvider", () => {
  it("translates app keys, includes framework keys and sends the language to the server", () => {
    const { result } = renderHook(() => useNeoI18n(), { wrapper: i18nWrapper() });

    expect(result.current.t("app.hello", "네오")).toBe("안녕 네오");
    expect(result.current.t("neo.ui.next")).toBe("다음");
    expect(getNeoClientConfig().getLanguage?.()).toBe("ko");
    expect(document.documentElement.lang).toBe("ko");
  });

  it("switches language, remembers it and refetches cached queries", () => {
    const queryClient = new QueryClient();
    const invalidate = vi.spyOn(queryClient, "invalidateQueries");
    const { result } = renderHook(() => useNeoI18n(), {
      wrapper: ({ children }) => (
        <QueryClientProvider client={queryClient}>
          <NeoI18nProvider catalogs={catalogs} preferred={["ko"]}>
            {children}
          </NeoI18nProvider>
        </QueryClientProvider>
      ),
    });

    act(() => result.current.setLocale("en"));

    expect(result.current.locale).toBe("en");
    expect(result.current.t("app.hello", "Neo")).toBe("Hello Neo");
    expect(getNeoClientConfig().getLanguage?.()).toBe("en");
    expect(localStorage.getItem("neo.lang")).toBe("en");
    expect(invalidate).toHaveBeenCalled();
  });

  it("starts from the remembered language", () => {
    localStorage.setItem("neo.lang", "en");
    const { result } = renderHook(() => useNeoI18n(), {
      wrapper: i18nWrapper({ storageKey: "neo.lang" }),
    });
    expect(result.current.locale).toBe("en");
  });

  it("throws a clear error outside the provider", () => {
    expect(() => renderHook(() => useNeoI18n())).toThrow("NeoI18nProvider");
  });
});

describe("helpers", () => {
  it("does not retry 401/403 but retries other failures twice", () => {
    expect(retryUnlessUnauthorized(0, new ApiError(401, {}))).toBe(false);
    expect(retryUnlessUnauthorized(0, new ApiError(403, {}))).toBe(false);
    expect(retryUnlessUnauthorized(0, new ApiError(500, {}))).toBe(true);
    expect(retryUnlessUnauthorized(2, new TypeError("network"))).toBe(false);
  });

  it("matches queries by the request path in the key", () => {
    const heroes = queryKeyStartsWith("/api/heroes");
    expect(heroes({ queryKey: ["/api/heroes", { page: 1 }] })).toBe(true);
    expect(heroes({ queryKey: ["/api/heroes/3"] })).toBe(true);
    expect(heroes({ queryKey: ["/api/account/me"] })).toBe(false);
    expect(heroes({ queryKey: [42] })).toBe(false);
  });

  it("computes the page window like the Blazor pager", () => {
    expect(pageWindow(1, 3)).toEqual([1, 2, 3]);
    expect(pageWindow(5, 20)).toEqual([3, 4, 5, 6, 7]);
    expect(pageWindow(20, 20)).toEqual([16, 17, 18, 19, 20]);
    expect(pageWindow(1, 0)).toEqual([]);
  });
});
