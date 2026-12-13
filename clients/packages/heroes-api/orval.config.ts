import { defineConfig } from "orval";

// 입력: clients/openapi/heroes.json — 서버 테스트(SpaClientTests.Openapi_contract...)가 만든 API 계약.
// 서버 API 를 바꾸면: NEO_UPDATE_OPENAPI=1 dotnet test --filter Openapi_contract → npm run generate
const input = { target: "../../openapi/heroes.json" };

export default defineConfig({
  // TanStack Query 훅 + 타입 (웹·모바일 공용). 요청은 @neo/client 의 neoFetch 가 보낸다.
  heroes: {
    input,
    output: {
      target: "src/generated/heroes.ts",
      client: "react-query",
      httpClient: "fetch",
      mode: "single",
      // 헤더 매개변수(If-Match 등)를 함수 · 훅 인자로 — 예: updateX(id, data, { "If-Match": ifMatch(rowVersion) })
      headers: true,
      clean: true,
      override: {
        mutator: { path: "src/fetcher.ts", name: "heroesFetch" },
        // neoFetch 는 성공하면 본문만 돌려주고, 실패하면 ApiError(ProblemDetails)를 던진다.
        fetch: { includeHttpResponseReturnType: false },
        query: { signal: true },
      },
    },
  },
});
