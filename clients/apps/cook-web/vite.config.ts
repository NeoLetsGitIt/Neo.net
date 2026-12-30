import { neoStaticTheme } from "@neo/ui/static-theme";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

const framework = "../../../src/Framework";

// 대전만 보드게임 서버(samples/Board)를 쓴다. 개발 · 미리 보기에서는 그 서버로 넘긴다
const target = process.env.NEO_API_URL ?? "http://localhost:5230";
const proxy = {
  "/api": { target },
  "/account": { target },
  "/hubs": { target, ws: true },
};

// 혼자 하기에는 서버가 없어도 되니 dist 를 아무 데나 올려도 되게 상대 주소로 만든다
export default defineConfig({
  base: "./",
  plugins: [
    react(),
    neoStaticTheme({
      theme: `${framework}/Core/Neo.Core/Theming/Themes/neon-rain.json`,
      fonts: `${framework}/Presentation/Neo.Web/Theming/Fonts`,
    }),
  ],
  server: { port: 5240, proxy },
  preview: { port: 5240, proxy },
});
