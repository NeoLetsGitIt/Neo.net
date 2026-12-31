import { fileURLToPath } from "node:url";
import { neoSettings } from "@neo/settings";
import tailwindcss from "@tailwindcss/vite";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

// 저장소 루트 — 화면 문구 카탈로그(src/Services/.../Localization/*.json)를 그대로 읽는다.
const repoRoot = fileURLToPath(new URL("../../..", import.meta.url));

const texts = `${repoRoot}/src/Services/Starter/Neo.Starter.Contracts/Localization/starter-client.ko.json`;

// 개발 중: Vite(5173)가 /api 를 Starter 서버로 넘긴다 → 브라우저 입장에서는 같은 출처라 쿠키 로그인이 그대로 동작한다.
const apiTarget = process.env.NEO_API_URL ?? "http://localhost:5299";

export default defineConfig({
  // 서버의 MapNeoSpa("app") 와 같은 경로. 화면 주소는 /app/items, /app/login …
  base: "/app/",
  plugins: [react(), tailwindcss(), neoSettings({ app: "app.json", texts, live: [texts] })],
  server: {
    port: 5173,
    fs: { allow: [repoRoot] },
    proxy: {
      "/api": { target: apiTarget, changeOrigin: false },
      "/neo": { target: apiTarget, changeOrigin: false }, // 테마 (/neo/theme.css)
      // 소셜 로그인 (시작 · 제공자에서 돌아오는 주소)
      "/account": { target: apiTarget, changeOrigin: false },
      "/signin-": { target: apiTarget, changeOrigin: false },
    },
  },
  build: {
    // 기본은 dist/. Docker·로컬 서버 실행용으로는 NEO_SPA_OUT 에 Neo.Starter.Web/wwwroot/app 을 준다.
    outDir: process.env.NEO_SPA_OUT ?? "dist",
    emptyOutDir: true,
  },
  test: {
    environment: "jsdom",
  },
});
