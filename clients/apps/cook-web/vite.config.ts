import react from "@vitejs/plugin-react";
import { defineConfig } from "vitest/config";

// 서버가 없는 게임이라 dist 를 아무 데나 올려도 되게 상대 주소로 만든다
export default defineConfig({
  base: "./",
  plugins: [react()],
  server: { port: 5240 },
  preview: { port: 5240 },
});
