import { neoSettings } from "@neo/settings";
import { neoStaticTheme } from "@neo/ui/static-theme";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";
import { cookProblems } from "./src/rules-check.ts";

const framework = "../../../src/Framework";

// 로그인 · 계정 저장 · 대전은 보드게임 서버(samples/Board)를 쓴다. 개발 · 미리 보기에서는 그 서버로 넘긴다
const target = process.env.NEO_API_URL ?? "http://localhost:5230";
const proxy = {
  "/api": { target },
  "/account": { target },
  "/hubs": { target, ws: true },
};

// dist 를 어느 경로에 올려도 되게 상대 주소로 만든다
export default defineConfig({
  base: "./",
  plugins: [
    react(),
    // 앱 이름을 index.html 에 넣고, rules.json 의 값이 잘못되었으면 멈춘다
    neoSettings({
      app: "app.json",
      texts: "localization/cook.ko.json",
      live: ["rules.json", "localization/cook.ko.json"],
      checks: { "rules.json": cookProblems },
    }),
    neoStaticTheme({
      theme: `${framework}/Core/Neo.Core/Theming/Themes/neon-rain.json`,
      fonts: `${framework}/Presentation/Neo.Web/Theming/Fonts`,
    }),
  ],
  server: { port: 5240, proxy },
  preview: { port: 5240, proxy },
});
