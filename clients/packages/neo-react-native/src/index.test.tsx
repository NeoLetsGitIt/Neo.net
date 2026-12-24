import { configureNeoClient, getNeoClientConfig, neoFetch } from "@neo/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import {
  act,
  cleanup,
  fireEvent,
  render,
  renderHook,
  screen,
  waitFor,
} from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { store } from "../test/expo-secure-store";
import { calls, next } from "../test/expo-web-browser";
import { Platform } from "../test/react-native";
import {
  Alert,
  devServerApiUrl,
  Field,
  NeoSessionProvider,
  Pager,
  type StoredSession,
  useNeoSession,
  useSocialLogin,
} from "./index";

const later = Date.now() + 3_600_000;
const saved: StoredSession = {
  accessToken: "saved-jwt",
  expiresAt: later,
  userId: "u1",
  email: "a@neo.test",
  name: "Neo",
};

function setup(queryClient = new QueryClient()) {
  const wrapper = ({ children }: { children: ReactNode }) => (
    <QueryClientProvider client={queryClient}>
      <NeoSessionProvider apiUrl="http://10.0.2.2:5190" storageKey="test.session">
        {children}
      </NeoSessionProvider>
    </QueryClientProvider>
  );
  return { queryClient, wrapper };
}

afterEach(() => {
  cleanup();
  store.clear();
  localStorage.clear();
  Platform.OS = "ios";
  calls.length = 0;
  configureNeoClient({ fetch: undefined });
});

/** 토큰 회전을 흉내 내는 서버. "access-N" 중 최신 것만 받는다. */
function tokenServer(options: { refresh?: () => Response } = {}) {
  let version = 0;
  const requests: string[] = [];
  const json = (body: unknown, status = 200) => new Response(JSON.stringify(body), { status });
  const server = vi.fn(async (input: RequestInfo | URL, init?: RequestInit) => {
    const path = new URL(String(input)).pathname;
    const token = new Headers(init?.headers).get("Authorization") ?? "";
    requests.push(`${path} ${token || init?.body}`);
    if (path.endsWith("/token/revoke")) return new Response(null, { status: 204 });
    if (path.endsWith("/token/refresh")) {
      if (options.refresh) return options.refresh();
      version++;
      return json({
        accessToken: `access-${version}`,
        expiresAtUtc: new Date(later).toISOString(),
        refreshToken: `refresh-${version}`,
        user: { id: "u1", email: "a@neo.test", displayName: "Neo" },
      });
    }
    return token === `Bearer access-${version}` && version > 0 ? json("ok") : json({}, 401);
  });
  configureNeoClient({ fetch: server as typeof fetch });
  return requests;
}

describe("token refresh", () => {
  const refreshable = { ...saved, accessToken: "access-0", refreshToken: "refresh-0" };
  const start = async (session: StoredSession) => {
    store.set("test.session", JSON.stringify(session));
    const { result } = renderHook(() => useNeoSession(), setup());
    await waitFor(() => expect(result.current.session).not.toBeNull());
    return result;
  };

  it("refreshes an expired token once before concurrent requests and stores the new one", async () => {
    const requests = tokenServer();
    const result = await start({ ...refreshable, expiresAt: Date.now() - 1000 });

    await act(async () => {
      expect(await Promise.all([neoFetch("/a"), neoFetch("/b")])).toEqual(["ok", "ok"]);
    });

    expect(requests.filter((r) => r.includes("/token/refresh"))).toEqual([
      '/api/account/token/refresh {"refreshToken":"refresh-0"}',
    ]);
    expect(result.current.session?.accessToken).toBe("access-1");
    expect(JSON.parse(store.get("test.session") ?? "{}").refreshToken).toBe("refresh-1");
  });

  it("refreshes after a 401 and sends the request again", async () => {
    const requests = tokenServer();
    await start(refreshable);
    await act(async () => expect(await neoFetch("/a")).toBe("ok"));
    expect(requests.map((r) => r.split(" ")[0])).toEqual([
      "/a",
      "/api/account/token/refresh",
      "/a",
    ]);
  });

  it("signs out when the server rejects the refresh token", async () => {
    tokenServer({ refresh: () => new Response("{}", { status: 401 }) });
    const result = await start(refreshable);
    await act(async () => {
      await expect(neoFetch("/a")).rejects.toMatchObject({ status: 401 });
    });
    expect(result.current.session).toBeNull();
    expect(store.has("test.session")).toBe(false);
  });

  it("keeps the session when the refresh fails for a temporary reason", async () => {
    tokenServer({ refresh: () => new Response("{}", { status: 503 }) });
    const result = await start(refreshable);
    await act(async () => {
      await expect(neoFetch("/a")).rejects.toMatchObject({ status: 401 });
    });
    expect(result.current.session?.refreshToken).toBe("refresh-0");
  });

  it("revokes the refresh token on sign out", async () => {
    const requests = tokenServer();
    const result = await start(refreshable);
    await act(() => result.current.signOut());
    expect(requests).toEqual(['/api/account/token/revoke {"refreshToken":"refresh-0"}']);
  });
});

describe("NeoSessionProvider", () => {
  it("restores the saved session and sends its token with requests", async () => {
    store.set("test.session", JSON.stringify(saved));
    const { result } = renderHook(() => useNeoSession(), setup());

    await waitFor(() => expect(result.current.ready).toBe(true));
    expect(result.current.session?.name).toBe("Neo");
    const config = getNeoClientConfig();
    expect(config.baseUrl).toBe("http://10.0.2.2:5190");
    expect(config.credentials).toBe("omit");
    expect(await config.getToken?.()).toBe("saved-jwt");
  });

  it("signs in, remembers the session and clears everything on sign out", async () => {
    const { queryClient, wrapper } = setup();
    const clear = vi.spyOn(queryClient, "clear");
    const { result } = renderHook(() => useNeoSession(), { wrapper });
    await waitFor(() => expect(result.current.ready).toBe(true));
    expect(result.current.session).toBeNull();

    await act(() => result.current.signIn(saved));
    expect(JSON.parse(store.get("test.session") ?? "{}").accessToken).toBe("saved-jwt");

    await act(() => result.current.signOut());
    expect(result.current.session).toBeNull();
    expect(store.has("test.session")).toBe(false);
    expect(clear).toHaveBeenCalled();
  });

  it("signs out when the server answers 401", async () => {
    store.set("test.session", JSON.stringify(saved));
    const { result } = renderHook(() => useNeoSession(), setup());
    await waitFor(() => expect(result.current.session).not.toBeNull());

    act(() => getNeoClientConfig().onUnauthorized?.({} as never));
    await waitFor(() => expect(result.current.session).toBeNull());
  });

  it("uses localStorage in the web preview", async () => {
    Platform.OS = "web";
    localStorage.setItem("test.session", JSON.stringify(saved));
    const { result } = renderHook(() => useNeoSession(), setup());
    await waitFor(() => expect(result.current.session?.accessToken).toBe("saved-jwt"));
  });
});

describe("useSocialLogin", () => {
  it("opens the server login in the browser and signs in with the returned token", async () => {
    next.result = {
      type: "success",
      url: `neotest://auth#access_token=social-jwt&expires_at=${Math.floor(later / 1000)}&email=s%40neo.test`,
    };
    const { result } = renderHook(
      () => ({ social: useSocialLogin(), session: useNeoSession() }),
      setup(),
    );
    await waitFor(() => expect(result.current.session.ready).toBe(true));

    let outcome: unknown;
    await act(async () => {
      outcome = await result.current.social.signInWith("Google");
    });

    expect(outcome).toEqual({ status: "signed-in" });
    expect(calls[0]?.url).toBe(
      "http://10.0.2.2:5190/account/mobile-login/Google?redirectUri=neotest%3A%2F%2Fauth",
    );
    expect(result.current.session.session?.accessToken).toBe("social-jwt");
  });

  it("reports cancel and server errors without signing in", async () => {
    const { result } = renderHook(() => useSocialLogin(), setup());
    next.result = { type: "cancel" };
    expect(await result.current.signInWith("Kakao")).toEqual({ status: "cancelled" });
    next.result = { type: "success", url: "neotest://auth#error_description=거부됨" };
    expect(await result.current.signInWith("Kakao")).toEqual({ status: "error", error: "거부됨" });
  });
});

describe("components and helpers", () => {
  it("points at the PC running Metro during development", () => {
    expect(devServerApiUrl(5190)).toBe("http://192.168.0.10:5190");
  });

  it("Field shows the server error, Alert hides without a message", () => {
    const { container } = render(<Alert />);
    expect(container.innerHTML).toBe("");
    render(<Field label="이름" error="이름을 입력하세요." value="" onChangeText={() => {}} />);
    expect(screen.getByText("이름을 입력하세요.")).toBeTruthy();
    expect(screen.getByLabelText("이름")).toBeTruthy();
  });

  it("Pager moves between pages and hides for one page", () => {
    const { container } = render(<Pager page={1} totalPages={1} onPageChange={() => {}} />);
    expect(container.innerHTML).toBe("");
    const onPageChange = vi.fn();
    render(<Pager page={2} totalPages={9} onPageChange={onPageChange} />);
    expect(screen.getAllByRole("button").map((b) => b.textContent)).toEqual([
      "이전",
      "1",
      "2",
      "3",
      "다음",
    ]);
    fireEvent.click(screen.getByText("다음"));
    fireEvent.click(screen.getByText("1"));
    expect(onPageChange.mock.calls).toEqual([[3], [1]]);
  });
});
