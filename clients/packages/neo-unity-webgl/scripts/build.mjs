// NeoRealtimeBridge.jspre 를 만든다 — Unity 가 WebGL 빌드의 JS 앞부분에 그대로 넣는 파일 (.jspre).
// scripts/pack-unity.ps1 이 이 결과를 clients/unity/com.neoletsgitit.client/Plugins/WebGL 로 복사한다.
import { mkdirSync } from "node:fs";
import { dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { build } from "esbuild";

const root = join(dirname(fileURLToPath(import.meta.url)), "..");
mkdirSync(join(root, "dist"), { recursive: true });
await build({
  entryPoints: [join(root, "src/entry.ts")],
  outfile: join(root, "dist/NeoRealtimeBridge.jspre"),
  bundle: true,
  format: "iife",
  platform: "browser",
  target: "es2017",
  minify: true,
  legalComments: "eof",
  banner: {
    js: "// Neo.net Unity WebGL 실시간 브리지 (@microsoft/signalr 포함) — 생성 파일, 고치지 않는다",
  },
});
console.log("dist/NeoRealtimeBridge.jspre");
