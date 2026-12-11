// Starter API 의 게임 · 앱 TS 클라이언트 (Cocos Creator · 웹 게임 · Node 봇) — React 없이 @neo/game-client 세션으로 부른다.
// generated/ 는 neo-codegen 의 tsClient 출력 (model/Starter, docs/ENTITY_CODEGEN.md §11.7) — 엔티티 XML 을 고친 뒤 다시 생성한다:
//   dotnet neo-codegen generate model/Starter
//
//   const neo = new NeoClient({ baseUrl: "https://api.example.com" });
//   const api = createStarterApi(neo);
//   const page = await api.notes.list({ q: "검색어" });
export * from "./generated/StarterApi.g";
