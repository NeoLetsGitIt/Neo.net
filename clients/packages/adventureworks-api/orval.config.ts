import { defineConfig } from "orval";

// 입력: clients/openapi/adventureworks.json — 실행 중인 서버에서 받은 API 계약.
// 서버 API 를 바꾸면: 서버를 띄우고 node scripts/save-openapi.mjs adventureworks http://localhost:5210 → npm run generate
const input = { target: "../../openapi/adventureworks.json" };

export default defineConfig({
  // TanStack Query 훅 + 타입 (웹·모바일 공용). 요청은 @neo/client 의 neoFetch 가 보낸다.
  adventureworks: {
    input,
    output: {
      target: "src/generated/adventureworks.ts",
      client: "react-query",
      httpClient: "fetch",
      mode: "single",
      // 헤더 매개변수(If-Match 등)를 함수 · 훅 인자로 — 예: updateX(id, data, { "If-Match": ifMatch(rowVersion) })
      headers: true,
      clean: true,
      override: {
        mutator: { path: "src/fetcher.ts", name: "adventureWorksFetch" },
        fetch: { includeHttpResponseReturnType: false },
        query: { signal: true },
      },
    },
  },
});
