import { readFileSync } from "node:fs";
import { resolve } from "node:path";
import { describe, expect, it, vi } from "vitest";
import { parseStoredSession, sessionFromRedirect, sessionFromToken } from "./session-core";
import { colors, radius, resolveTheme, theme } from "./theme";

describe("session values", () => {
  it("builds a session from the token response", () => {
    const s = sessionFromToken({
      accessToken: "jwt",
      expiresAtUtc: "2030-01-01T00:00:00Z",
      user: { id: "u1", email: "a@neo.test", displayName: null },
    });
    expect(s).toEqual({
      accessToken: "jwt",
      expiresAt: Date.parse("2030-01-01T00:00:00Z"),
      userId: "u1",
      email: "a@neo.test",
      name: "a@neo.test",
    });
  });

  it("reads the social login redirect fragment", () => {
    const ok = sessionFromRedirect(
      "neotest://auth#access_token=jwt&expires_at=1900000000&user_id=u1&email=a%40neo.test&name=Neo",
    );
    expect(ok).toMatchObject({ accessToken: "jwt", expiresAt: 1_900_000_000_000, name: "Neo" });
    expect(
      sessionFromRedirect(
        "neotest://auth#access_token=jwt&expires_at=1900000000&refresh_token=r%2B1&refresh_expires_at=1900000500",
      ),
    ).toMatchObject({ refreshToken: "r+1", refreshExpiresAt: 1_900_000_500_000 });
    expect(sessionFromRedirect("neotest://auth#error=access_denied")).toEqual({
      error: "access_denied",
    });
    expect(sessionFromRedirect("neotest://auth")).toEqual({ error: "missing access_token" });
  });

  it("ignores broken or expired stored sessions", () => {
    const now = 1_000;
    const valid = JSON.stringify({ accessToken: "jwt", expiresAt: 2_000, email: "a@neo.test" });
    expect(parseStoredSession(valid, now)).toMatchObject({
      accessToken: "jwt",
      name: "a@neo.test",
    });
    expect(
      parseStoredSession(JSON.stringify({ accessToken: "jwt", expiresAt: 500 }), now),
    ).toBeNull();
    // 액세스 토큰이 만료됐어도 리프레시 토큰이 살아 있으면 이어 쓴다
    const refreshable = { accessToken: "jwt", expiresAt: 500, refreshToken: "r" };
    expect(
      parseStoredSession(JSON.stringify({ ...refreshable, refreshExpiresAt: 2_000 }), now),
    ).toMatchObject({ refreshToken: "r", refreshExpiresAt: 2_000 });
    expect(
      parseStoredSession(JSON.stringify({ ...refreshable, refreshExpiresAt: 900 }), now),
    ).toBeNull();
    expect(parseStoredSession("{not json", now)).toBeNull();
    expect(parseStoredSession(null, now)).toBeNull();
  });
});

describe("theme", () => {
  it("uses the default theme of the web design tokens (@neo/ui tokens.css)", () => {
    const css = readFileSync(resolve(process.cwd(), "../ui/src/tokens.css"), "utf8");
    const token = (name: string) =>
      css.match(new RegExp(`--neo-${name}:\\s*([^;]+);`))?.[1]?.trim();
    expect(theme.name).toBe(token("theme"));
    expect(colors.primary).toBe(token("color-primary"));
    expect(colors.onPrimary).toBe(token("color-on-primary"));
    expect(colors.text).toBe(token("color-text"));
    expect(colors.background).toBe(token("color-background"));
    expect(`${radius}px`).toBe(token("radius"));
  });

  it("picks the theme named in app.json and falls back to the default", () => {
    const warn = vi.spyOn(console, "warn").mockImplementation(() => {});
    expect(resolveTheme("studio")).toMatchObject({ name: "studio", dark: true });
    expect(resolveTheme(undefined).name).toBe("gallery");
    expect(warn).not.toHaveBeenCalled();
    expect(resolveTheme("nope").name).toBe("gallery");
    expect(warn).toHaveBeenCalledOnce();
    warn.mockRestore();
  });
});
