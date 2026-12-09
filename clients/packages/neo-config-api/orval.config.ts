import { defineConfig } from "orval";

// 입력: clients/openapi/neo-config.json — 서버 테스트(ConfigOpenApiContractTests.Openapi_contract...)가 만든 설정 API 계약.
// 엔드포인트는 엔티티 XML(model/CommonDB/Config)에서 생성된다 → 모델을 바꾸면:
//   dotnet neo-codegen generate model/CommonDB/Config → NEO_UPDATE_OPENAPI=1 dotnet test --filter Openapi_contract → npm run generate
const input = { target: "../../openapi/neo-config.json" };

export default defineConfig({
  // TanStack Query 훅 + 타입 (웹·모바일 공용). 요청은 @neo/client 의 neoFetch 가 보낸다.
  config: {
    input,
    output: {
      target: "src/generated/neo-config.ts",
      client: "react-query",
      httpClient: "fetch",
      mode: "single",
      clean: true,
      // 헤더 파라미터 (If-Match — 행 버전 동시성) 도 함수 인자로 만든다. 값은 응답의 rowVersion: `"${dto.rowVersion}"`
      headers: true,
      override: {
        mutator: { path: "src/fetcher.ts", name: "neoConfigFetch" },
        // neoFetch 는 성공하면 본문만 돌려주고, 실패하면 ApiError(ProblemDetails)를 던진다.
        fetch: { includeHttpResponseReturnType: false },
        query: { signal: true },
      },
    },
  },
});
