// 엔진(cc) 없이 Node 에서 도는 테스트: 규칙 · 봇 · (서버를 띄운 뒤) 시나리오.
// 이 폴더에는 node_modules 가 없어도 된다 — clients/ 의 vitest 로 돌리고, @neo/game-client 는 저장소의 TS 소스를 바로 쓴다.
//   cd clients; npx vitest run --config ../samples/Drop/cocos/vitest.config.mjs
//   서버를 띄운 뒤 시나리오까지:  $env:NEO_DROP_URL="http://localhost:5090"; npx vitest run --config ../samples/Drop/cocos/vitest.config.mjs
import { fileURLToPath } from "node:url";

const here = (path) => fileURLToPath(new URL(path, import.meta.url));

export default {
  root: here("."),
  // cocos/tsconfig.json 은 Cocos 가 만드는 temp/tsconfig.cocos.json 을 extends 한다 — 에디터를 연 적 없는 곳(CI)에는 없으니 읽지 않는다
  oxc: { tsconfig: false },
  resolve: {
    alias: {
      "@neo/game-client/realtime": here(
        "../../../clients/packages/neo-game-client/src/realtime.ts",
      ),
      "@neo/game-client": here("../../../clients/packages/neo-game-client/src/index.ts"),
    },
  },
  test: {
    include: ["test/**/*.test.ts"],
    globals: true,
    testTimeout: 60_000,
  },
};
