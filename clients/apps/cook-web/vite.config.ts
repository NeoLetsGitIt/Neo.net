import { neoStaticTheme } from "@neo/ui/static-theme";
import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

const framework = "../../../src/Framework";

// 서버가 없는 게임이라 dist 를 아무 데나 올려도 되게 상대 주소로 만든다
export default defineConfig({
  base: "./",
  plugins: [
    react(),
    neoStaticTheme({
      theme: `${framework}/Core/Neo.Core/Theming/Themes/neon-rain.json`,
      fonts: `${framework}/Presentation/Neo.Web/Theming/Fonts`,
    }),
  ],
  server: { port: 5240 },
  preview: { port: 5240 },
});
