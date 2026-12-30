import { configureNeoClient } from "@neo/client";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { StrictMode } from "react";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { NeoI18nProvider } from "../i18n";
import { NeoLoginPage } from "./index";

const providers = [
  { name: "Google", displayName: "Google" },
  { name: "KakaoTalk", displayName: "카카오" },
  { name: "Naver", displayName: "네이버" },
];
let offered = providers;
const sent: string[] = [];

beforeEach(() => {
  offered = providers;
  sent.length = 0;
  configureNeoClient({
    baseUrl: "",
    fetch: async (url: RequestInfo | URL) => {
      sent.push(String(url));
      return new Response(JSON.stringify(offered), {
        headers: { "Content-Type": "application/json" },
      });
    },
  });
});
afterEach(() => {
  cleanup();
  vi.unstubAllGlobals();
  window.history.replaceState(null, "", "/");
});

const show = (address = "/app/login") => {
  window.history.replaceState(null, "", address);
  render(
    <StrictMode>
      <QueryClientProvider client={new QueryClient()}>
        <NeoI18nProvider catalogs={{ ko: {} }} locale="ko" storageKey={null}>
          <NeoLoginPage onSignedIn={() => {}} />
        </NeoI18nProvider>
      </QueryClientProvider>
    </StrictMode>,
  );
};

it("leaves for the chosen provider and comes back above the login screen", async () => {
  show();
  await screen.findByRole("button", { name: "Google로 계속하기" });
  screen.getByRole("button", { name: "네이버로 계속하기" });

  const assign = vi.fn();
  vi.stubGlobal("location", { href: "http://localhost/app/login", pathname: "/app/login", assign });
  fireEvent.click(screen.getByRole("button", { name: "카카오로 계속하기" }));
  const url = new URL(assign.mock.calls[0]?.[0], "http://localhost");
  expect(url.pathname).toBe("/account/external-login/KakaoTalk");
  expect(Object.fromEntries(url.searchParams)).toEqual({
    returnUrl: "/app/",
    errorUrl: "/app/login",
    rememberMe: "true",
  });
  const button = screen.getByRole("button", { name: "카카오로 계속하기" }) as HTMLButtonElement;
  expect(button.disabled).toBe(true);
});

it("shows no social area when the server has no provider keys", async () => {
  offered = [];
  show();
  await vi.waitFor(() => expect(sent).toContain("/api/account/external-providers"));
  expect(screen.queryByText("또는")).toBeNull();
});

it("shows why the social login failed and clears it from the address", async () => {
  show(
    `/app/login?x=1#error=account.external_email_exists&error_description=${encodeURIComponent("이미 가입된 이메일")}`,
  );
  expect((await screen.findByRole("alert")).textContent).toContain("이미 가입된 이메일");
  expect(window.location.hash).toBe("");
  expect(window.location.search).toBe("?x=1");
});

it("asks for the code when the account uses two-factor sign-in", async () => {
  show("/app/login#error=account.two_factor_required&error_description=code");
  await screen.findByLabelText(/인증 코드/);
  expect(screen.queryByRole("alert")).toBeNull();
});
