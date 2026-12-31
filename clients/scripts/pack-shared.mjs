// 공용 TS 패키지(@neo/client, @neo/game-client, @neo/world-protocol, @neo/world-client, @neo/i18n, @neo/settings, @neo/ui, @neo/react, @neo/app, @neo/react-native)를 다른 저장소에서 받을 수 있는 npm 패키지로 만든다.
//
//   node scripts/pack-shared.mjs --version 1.2.0                 → artifacts/npm/*.tgz
//   (올리기는 .github/workflows/publish-framework.yml 이 이 묶음으로 한다 — scripts/pack-framework.ps1 참고)
//
// 이 저장소 안에서는 TS 소스를 그대로 쓴다(workspace). 배포본은 JS + 타입 선언(.d.ts)으로 컴파일하고,
// 이름을 @<scope>/<name> 으로 바꾼다. GitHub Packages 는 scope 가 저장소 소유자(조직) 이름이어야 하기 때문이다.
// 받는 쪽은 npm 별칭으로 원래 이름을 유지한다:  "@neo/client": "npm:@neoletsgitit/client@^1.2.0"
// 그래서 서비스 코드의 import "@neo/client" 는 두 저장소에서 똑같다.

import { execFileSync } from "node:child_process";
import {
  copyFileSync,
  existsSync,
  mkdirSync,
  readdirSync,
  readFileSync,
  rmSync,
  statSync,
  writeFileSync,
} from "node:fs";
import { dirname, join, relative, resolve } from "node:path";
import { fileURLToPath, pathToFileURL } from "node:url";
import { parseArgs } from "node:util";

const { values: args } = parseArgs({
  options: {
    version: { type: "string" },
    scope: { type: "string", default: "neoletsgitit" },
    registry: { type: "string", default: "https://npm.pkg.github.com" },
    out: { type: "string", default: "../artifacts/npm" },
  },
});

if (!args.version || !/^\d+\.\d+\.\d+(-[0-9A-Za-z.-]+)?$/.test(args.version)) {
  console.error("--version 1.2.0 처럼 SemVer 버전을 주세요.");
  process.exit(1);
}

const clients = resolve(dirname(fileURLToPath(import.meta.url)), "..");
const work = join(clients, ".publish");
const out = resolve(clients, args.out);
const isWindows = process.platform === "win32";

/** 배포할 패키지: 폴더 → 배포 이름 */
const packages = [
  { dir: "neo-client", name: "client", node: true },
  // 게임 · 앱 SDK (React 없음). 실시간은 @microsoft/signalr 를 peer 로. node: 묶은 뒤 Node ESM 으로 진입점을 불러 본다
  { dir: "neo-game-client", name: "game-client", node: true },
  // 존 서버 패킷 프레임 · 생성 코덱 (의존성 없음, Cocos 웹 · 네이티브 · Node 봇)
  { dir: "neo-world-protocol", name: "world-protocol", node: true },
  // 존 서버 클라이언트 (WebSocket — 입장 · 존 이동 · 재접속 · 보간 · 예측). game-client · world-protocol 을 peer 로
  { dir: "neo-world-client", name: "world-client" }, // peer(game-client · world-protocol)는 워크스페이스에서 TS 소스라 Node 로 불러 보지 않는다 (Cocos · 번들러가 쓴다)
  { dir: "neo-i18n", name: "i18n", node: true },
  { dir: "neo-settings", name: "settings", node: true }, // 설정 파일(app.json · rules.json)용 Vite 플러그인과 검사. vite 를 peer 로
  { dir: "ui", name: "ui" },
  { dir: "neo-react", name: "react" }, // client·i18n·ui 를 peer 로 쓴다
  { dir: "neo-app", name: "app" }, // 작은 앱의 화면 부품. client 와 Capacitor 는 선택 peer ("./native" 를 쓸 때)
  { dir: "neo-react-native", name: "react-native" }, // client·react 와 Expo 모듈을 peer 로 쓴다 (Metro 가 번들)
];

/**
 * tsc(Bundler 해석)는 상대 import 를 "./account" 처럼 확장자 없이 내보낸다. 번들러는 괜찮지만
 * 엄격한 ESM 해석(Node, 브라우저, Cocos Creator 의 모듈 해석)은 파일을 찾지 못한다 → ".js" (폴더면 "/index.js") 를 붙인다.
 */
function addJsExtensions(dir) {
  for (const entry of readdirSync(dir)) {
    const path = join(dir, entry);
    if (statSync(path).isDirectory()) {
      addJsExtensions(path);
      continue;
    }
    if (!/\.(js|d\.ts)$/.test(entry)) continue;
    const text = readFileSync(path, "utf8");
    const fixed = text.replace(
      /(\bfrom\s*|\bimport\s*\(\s*|\bimport\s+)(["'])(\.\.?\/[^"']*?)\2/g,
      (match, lead, quote, spec) => {
        if (/\.(m?js|json|css)$/.test(spec)) return match;
        const base = resolve(dirname(path), spec);
        if (existsSync(`${base}.js`) || existsSync(`${base}.d.ts`))
          return `${lead}${quote}${spec}.js${quote}`;
        if (existsSync(join(base, "index.js")) || existsSync(join(base, "index.d.ts")))
          return `${lead}${quote}${spec}/index.js${quote}`;
        return match;
      },
    );
    if (fixed !== text) writeFileSync(path, fixed);
  }
}

/**
 * 워크스페이스 안의 "@neo/client": "*" 같은 참조를 배포 버전 범위로 바꾼다.
 * 이름은 그대로 둔다 — 받는 쪽이 같은 이름의 별칭("@neo/client": "npm:@scope/client@^1.2.0")으로 설치하므로
 * peer 가 그 별칭으로 채워진다 (설정 값을 담는 @neo/client 가 한 벌만 있어야 하므로 dependencies 가 아니라 peer).
 */
function pinWorkspace(deps) {
  if (!deps) return undefined;
  return Object.fromEntries(
    Object.entries(deps).map(([name, range]) => [
      name,
      name.startsWith("@neo/") && range === "*" ? `^${args.version}` : range,
    ]),
  );
}

rmSync(work, { recursive: true, force: true });
mkdirSync(out, { recursive: true });

for (const pkg of packages) {
  const source = join(clients, "packages", pkg.dir);
  const target = join(work, pkg.dir);
  const manifest = JSON.parse(readFileSync(join(source, "package.json"), "utf8"));
  mkdirSync(target, { recursive: true });

  // 1) 컴파일: 원래 tsconfig 를 이어받고 출력만 켠다 (테스트 파일 제외)
  const toSource = relative(target, source).replaceAll("\\", "/");
  writeFileSync(
    join(target, "tsconfig.json"),
    JSON.stringify(
      {
        extends: `${toSource}/tsconfig.json`,
        compilerOptions: {
          noEmit: false,
          declaration: true,
          rootDir: `${toSource}/src`,
          outDir: "dist",
        },
        include: [`${toSource}/src`],
        exclude: [`${toSource}/src/**/*.test.ts`, `${toSource}/src/**/*.test.tsx`],
      },
      null,
      2,
    ),
  );
  const tsc = join(clients, "node_modules", "typescript", "bin", "tsc");
  execFileSync(process.execPath, [tsc, "-p", join(target, "tsconfig.json")], { stdio: "inherit" });
  addJsExtensions(join(target, "dist"));

  // 2) 진입점: "./src/web/index.ts" → { types: "./dist/web/index.d.ts", default: "./dist/web/index.js" }
  //    CSS 같은 비 TS 파일은 그대로 복사
  const exports = {};
  for (const [key, path] of Object.entries(manifest.exports ?? { ".": "./src/index.ts" })) {
    if (!/\.tsx?$/.test(path)) continue;
    const base = path.replace(/^\.\/src\//, "./dist/").replace(/\.tsx?$/, "");
    exports[key] = { types: `${base}.d.ts`, default: `${base}.js` };
  }
  for (const file of readdirSync(join(source, "src")).filter((f) => f.endsWith(".css"))) {
    copyFileSync(join(source, "src", file), join(target, "dist", file));
    exports[`./${file}`] = `./dist/${file}`;
  }

  // 3) 배포용 package.json
  const published = {
    name: `@${args.scope}/${pkg.name}`,
    version: args.version,
    description: `Neo.net ${manifest.name} — Neo.net 서버와 함께 쓰는 공용 TS 패키지`,
    type: "module",
    exports,
    files: ["dist"],
    sideEffects: Object.keys(exports).some((k) => k.endsWith(".css")) ? ["*.css"] : false,
    ...(manifest.dependencies && { dependencies: pinWorkspace(manifest.dependencies) }),
    ...(manifest.peerDependencies && { peerDependencies: pinWorkspace(manifest.peerDependencies) }),
    ...(manifest.peerDependenciesMeta && { peerDependenciesMeta: manifest.peerDependenciesMeta }),
    repository: {
      type: "git",
      url: "git+https://github.com/NeoLetsGitIt/Neo.net.git",
      directory: `clients/packages/${pkg.dir}`,
    },
    publishConfig: { registry: args.registry },
  };
  writeFileSync(join(target, "package.json"), `${JSON.stringify(published, null, 2)}\n`);
  writeFileSync(
    join(target, "README.md"),
    `# ${published.name}\n\nNeo.net 의 \`${manifest.name}\` 배포본입니다. 받는 쪽 package.json 에서 원래 이름으로 씁니다:\n\n` +
      "```json\n" +
      `"${manifest.name}": "npm:${published.name}@^${args.version}"\n` +
      "```\n\nhttps://github.com/NeoLetsGitIt/Neo.net/blob/master/docs/DISTRIBUTION.md\n",
  );

  // 3-1) React 없는 패키지는 Node ESM 으로 진입점마다 불러 본다 (엄격한 해석에서 깨지는 import 를 배포 전에 잡는다)
  //      선택 peer(@microsoft/signalr 등)는 clients/node_modules 에 있는 것을 쓴다
  if (pkg.node) {
    for (const entry of Object.values(exports)) {
      if (typeof entry === "string") continue;
      const url = pathToFileURL(join(target, entry.default)).href;
      try {
        await import(url);
      } catch (error) {
        throw new Error(
          `${published.name} 의 ${entry.default} 를 Node ESM 으로 불러오지 못했습니다: ${error.message}`,
        );
      }
    }
  }

  // 4) 묶기 (.tgz)
  // Windows 의 npm 은 .cmd 라서 cmd.exe 로 실행한다 (인자는 고정값뿐)
  const npmArgs = ["pack", "--pack-destination", out];
  const [cmd, cmdArgs] = isWindows
    ? ["cmd.exe", ["/d", "/c", "npm", ...npmArgs]]
    : ["npm", npmArgs];
  execFileSync(cmd, cmdArgs, { cwd: target, stdio: "inherit" });
  console.log(`만듦: ${published.name}@${args.version}`);
}
