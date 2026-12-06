// 실행 중인 서버의 OpenAPI 문서를 clients/openapi/<name>.json 으로 저장한다 (TS SDK 생성 입력).
//   node scripts/save-openapi.mjs adventureworks http://localhost:5210
// 서버 테스트(SpaClientTests.Openapi_contract...)가 쓰는 것과 같은 형식으로 정리한다 — servers 제거, 들여쓰기 2칸, LF.
import { writeFileSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";

const [name, baseUrl] = process.argv.slice(2);
if (!name || !baseUrl) {
  console.error("사용법: node scripts/save-openapi.mjs <이름> <서버 주소>");
  process.exit(1);
}

const response = await fetch(new URL("/swagger/v1/swagger.json", baseUrl));
if (!response.ok) throw new Error(`OpenAPI 문서를 받지 못했습니다: ${response.status}`);
const doc = await response.json();
delete doc.servers;

const target = join(dirname(fileURLToPath(import.meta.url)), "..", "openapi", `${name}.json`);
writeFileSync(target, `${JSON.stringify(doc, null, 2)}\n`);
console.log(`저장: ${target}`);
