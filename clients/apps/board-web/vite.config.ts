import { neoSettings } from "@neo/settings";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

// 개발 중: Vite(5176)가 API 와 허브를 보드게임 서버로 넘긴다
const target = process.env.NEO_API_URL ?? "http://localhost:5230";

// 포장 앱(clients/apps/board-app)에 넣을 때는 BOARD_APP=1 — 앱 안에서는 화면이 맨 위(/)에 있다
const app = process.env.BOARD_APP === "1";

export default defineConfig({
  base: app ? "/" : "/app/",
  plugins: [
    react(),
    // 앱 이름과 소개를 index.html 과 홈 화면용 manifest 에 넣는다
    neoSettings({
      app: "app.json",
      texts: "localization/board-web.ko.json",
      manifest: "manifest.webmanifest",
      live: ["localization/board-web.ko.json"],
      server: "src/server.ts#serverUrl",
    }),
  ],
  server: {
    port: 5176,
    proxy: {
      "/api": { target },
      "/neo": { target },
      "/account": { target },
      "/signin-": { target },
      "/hubs": { target, ws: true },
    },
  },
  build: {
    // 서버에서 바로 내줄 때는 NEO_SPA_OUT 에 samples/Board/Neo.Board.Server/wwwroot/app 을 준다 (samples/Board/start.ps1)
    outDir: app ? "../board-app/www" : (process.env.NEO_SPA_OUT ?? "dist"),
    emptyOutDir: true,
  },
});
