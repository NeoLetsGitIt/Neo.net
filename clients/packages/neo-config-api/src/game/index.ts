// Neo.Config 설정 API 의 게임 · 앱 클라이언트 ("@neo/config-api/game") — React 없이 @neo/game-client 세션으로 부른다.
// generated/ 는 neo-codegen 의 tsClient 출력 (model/CommonDB/Config) — 서버 · C# 클라이언트(Neo.Config.Client)와 같은 계약에서 생성.
//   dotnet run --project tools/Neo.CodeGen -- generate model/CommonDB/Config
export * from "./generated/ConfigApi.g";
