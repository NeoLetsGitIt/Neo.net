/**
 * 설정 파일(app.json · rules.json · 문구 카탈로그)을 화면에서 쓰기 위한 것. 빌드와 테스트에서만 쓴다 (Node).
 * Node 가 바로 읽는 파일이라(vite.config.ts · 스크립트) 다른 TS 파일을 불러오지 않는다.
 */
import { readdirSync, readFileSync } from "node:fs";
import { basename, join, relative, resolve } from "node:path";
import { type Plugin, parseSync } from "vite";

/** app.json. 이름과 소개는 문구 코드이고, 글은 언어마다 문구 파일에 있다. */
export interface AppInfo {
  /** 문구 코드 (예: "app.name") */
  name: string;
  /** 문구 코드. 홈 화면의 아이콘 아래처럼 자리가 좁은 곳에 */
  shortName?: string;
  /** 문구 코드 */
  description?: string;
  themeColor?: string;
}

const stripComments = (json: string) =>
  json.replace(
    /("(?:\\.|[^"\\])*")|\/\/[^\n]*|\/\*[\s\S]*?\*\//g,
    (_, text?: string) => text ?? "",
  );
function parse(json: string, file: string): unknown {
  try {
    return JSON.parse(stripComments(json));
  } catch (error) {
    throw new Error(`${file} 을 읽을 수 없습니다: ${(error as Error).message}`);
  }
}
/** 설명(//)이 있는 JSON 파일을 읽는다. */
export const readSettings = (file: string) => parse(readFileSync(file, "utf8"), file);

/** 있을 수 있는 가장 작은 값과 가장 큰 값. */
export interface Range {
  min: number;
  max: number;
  whole?: boolean;
}
export const between = (min: number, max: number): Range => ({ min, max });
/** 정수만. */
export const whole = (min: number, max: number): Range => ({ min, max, whole: true });

/**
 * 업무 값의 범위를 검사해 잘못된 곳을 항목 이름과 함께 돌려준다. `*` 는 목록이나 묶음의 모든 것이다.
 * 범위를 정하지 않은 수와 파일에 없는 항목(이름을 잘못 적은 것)도 알린다.
 */
export function ruleProblems(rules: unknown, ranges: Record<string, Range>): string[] {
  const problems: string[] = [];
  const patterns = Object.entries(ranges).map(([path, range]) => ({
    path,
    range,
    parts: path.split("."),
    isUsed: false,
  }));
  const visit = (value: unknown, at: string[]) => {
    if (value !== null && typeof value === "object") {
      for (const [key, inner] of Object.entries(value)) visit(inner, [...at, key]);
      return;
    }
    const found = patterns.find(
      ({ parts }) =>
        parts.length === at.length && parts.every((part, i) => part === "*" || part === at[i]),
    );
    if (found) found.isUsed = true;
    const name = at.join(".");
    if (!found) {
      if (typeof value === "number") problems.push(`${name}: 범위를 정하지 않은 값입니다`);
      return;
    }
    const { min, max, whole: isWhole } = found.range;
    if (typeof value !== "number" || value < min || value > max)
      problems.push(`${name}: ${min} 이상 ${max} 이하여야 합니다 (지금 ${JSON.stringify(value)})`);
    else if (isWhole && !Number.isInteger(value))
      problems.push(`${name}: 정수여야 합니다 (지금 ${value})`);
  };
  visit(rules, []);
  for (const { path, isUsed } of patterns) if (!isUsed) problems.push(`${path}: 값이 없습니다`);
  return problems;
}

const LOADER = "\0neo-settings-loader";
const LIVE = "\0neo-settings-live-";
const RESERVED = new Set(["default"]);
/** 화면에 들어가는 코드. 빌드할 때의 값을 바탕으로, 서버가 준 것 가운데 모양이 같은 것만 덮는다. */
const loader = `
const load = async () => {
  try {
    const from = typeof server === "function" ? server() : server;
    const response = await fetch((from ? from + "/app/" : import.meta.env.BASE_URL) + "settings.json", { cache: "no-cache", signal: AbortSignal.timeout(3000) });
    return response.status === 200 && response.headers.get("content-type")?.includes("json") ? await response.json() : undefined;
  } catch {
    return undefined;
  }
};
const data = await load();
const kind = (value) => (Array.isArray(value) ? "array" : value === null ? "null" : typeof value);
const merge = (built, next) => {
  if (kind(built) !== kind(next)) return built;
  if (kind(built) === "array") return built.length === 0 || next.every((item) => kind(item) === kind(built[0])) ? next : built;
  if (kind(built) !== "object") return next;
  return Object.fromEntries(Object.entries(built).map(([key, value]) => [key, key in next ? merge(value, next[key]) : value]));
};
export const live = (file, built) => (data?.[file] ? merge(built, data[file]) : built);`;

/**
 * Vite 플러그인.
 * - `import rules from "../rules.json"` 의 JSON 에 설명(//)을 쓸 수 있다.
 * - `checks`: 파일마다 검사. 잘못된 곳이 있으면 개발 서버와 빌드가 그 항목을 알리고 멈춘다.
 * - `app`: index.html 의 {{name}} · {{shortName}} · {{description}} · {{themeColor}} 를 app.json 의 값으로 바꾼다.
 * - `manifest`: 홈 화면에 설치하는 앱의 manifest. 같은 자리표시자를 쓰고, 빌드하면 파일 이름 그대로 맨 위에 놓인다.
 * - `live`: 화면이 열릴 때 서버에서 다시 받을 파일 (다시 빌드하지 않고 값과 글을 바꾼다). 서버의 MapNeoSettings 가 화면 폴더의 settings.json 으로 준다.
 *   서버가 답하지 않거나 고친 것이 없으면 빌드할 때의 값을 쓴다. 이 빌드가 모르는 항목과 종류가 다른 값은 버린다. 빌드에서만 하고 개발 서버와 테스트는 파일을 그대로 읽는다.
 * - `server`: 폰 앱처럼 화면이 서버 밖에 있을 때 서버 주소를 주는 함수나 값 ("src/connection.ts#serverUrl"). 그 서버의 /app/ 에서 받는다. 그 파일은 `live` 의 파일을 쓰지 않아야 한다.
 * - `texts`: 기본 언어의 문구 파일. app.json 의 name · shortName · description 은 여기서 찾을 문구 코드다. 없는 코드면 멈춘다.
 */
export function neoSettings(options: {
  app?: string;
  texts?: string;
  manifest?: string;
  live?: string[];
  server?: string;
  // biome-ignore lint/suspicious/noExplicitAny: 파일의 모양은 검사하는 쪽이 안다
  checks?: Record<string, (value: any) => string[]>;
}): Plugin {
  let root = process.cwd();
  let isLive = false;
  const read = (file: string) => readSettings(resolve(root, file)) as Record<string, string>;
  const fill = (source: string, quote: (value: string) => string) => {
    if (!options.app) return source;
    const app = read(options.app);
    const texts = options.texts ? read(options.texts) : {};
    return source.replace(/\{\{(\w+)\}\}/g, (_, key: string) => {
      const own = app[key];
      if (own === undefined) throw new Error(`${options.app} 에 "${key}" 가 없습니다.`);
      const value = ["name", "shortName", "description"].includes(key) ? texts[own] : own;
      if (value === undefined)
        throw new Error(
          `${options.app} 의 ${key}: 문구 코드 "${own}" 이 ${options.texts} 에 없습니다.`,
        );
      return quote(value);
    });
  };
  const manifest = (file: string) =>
    fill(readFileSync(resolve(root, file), "utf8"), (value) => JSON.stringify(value).slice(1, -1));
  const checked = (code: string, id: string) => {
    const value = parse(code, id);
    for (const [file, check] of Object.entries(options.checks ?? {})) {
      if (resolve(root, file) !== resolve(id)) continue;
      const problems = check(value);
      if (problems.length > 0)
        throw new Error(`${file} 의 값이 잘못되었습니다.\n- ${problems.join("\n- ")}`);
    }
    return value;
  };
  const liveFiles = () => (isLive ? (options.live ?? []) : []);
  /** 앱 이름의 문구가 바뀌었으면 index.html 에 넣어 둔 제목도 바꾼다. */
  const title = () => {
    if (!options.app || !options.texts) return "";
    const key = read(options.app).name ?? "";
    const [file, name] = [basename(options.texts), read(options.texts)[key]];
    return `const name = data?.[${JSON.stringify(file)}]?.[${JSON.stringify(key)}];
if (typeof name === "string" && document.title === ${JSON.stringify(name)}) document.title = name;`;
  };
  return {
    name: "neo-settings",
    enforce: "pre",
    configResolved(config) {
      root = config.root;
      isLive = config.command === "build" && !process.env.VITEST;
    },
    async resolveId(source, importer) {
      if (source === LOADER) return LOADER;
      if (!importer || !source.endsWith(".json") || liveFiles().length === 0) return null;
      const found = await this.resolve(source, importer, { skipSelf: true });
      const i = liveFiles().findIndex((file) => found && resolve(root, file) === resolve(found.id));
      return i < 0 ? null : `${LIVE}${i}`;
    },
    load(id) {
      if (id === LOADER) {
        const [file, name] = options.server?.split("#") ?? [];
        return [
          file
            ? `import { ${name} as server } from ${JSON.stringify(resolve(root, file).replaceAll("\\", "/"))};`
            : 'const server = "";',
          loader,
          title(),
        ].join("\n");
      }
      const file = id.startsWith(LIVE) ? liveFiles()[Number(id.slice(LIVE.length))] : undefined;
      if (!file) return null;
      const path = resolve(root, file);
      this.addWatchFile(path);
      const value = checked(readFileSync(path, "utf8"), path) as object;
      const names = Object.keys(value).filter(
        (key) => /^[A-Za-z_]\w*$/.test(key) && !RESERVED.has(key),
      );
      return [
        `import { live } from "${LOADER}";`,
        `const value = live(${JSON.stringify(basename(file))}, ${JSON.stringify(value)});`,
        "export default value;",
        ...names.map((key, i) => `const v${i} = value.${key}; export { v${i} as ${key} };`),
      ].join("\n");
    },
    transform(code, id) {
      if (!id.endsWith(".json")) return null;
      return { code: JSON.stringify(checked(code, id)), map: null };
    },
    transformIndexHtml: {
      order: "pre",
      handler: (html) =>
        fill(html, (value) =>
          value.replaceAll("&", "&amp;").replaceAll('"', "&quot;").replaceAll("<", "&lt;"),
        ),
    },
    configureServer(server) {
      const file = options.manifest;
      if (!file) return;
      server.middlewares.use((request, response, next) => {
        if (request.url?.split("?")[0] !== `${server.config.base}${basename(file)}`) return next();
        response.setHeader("Content-Type", "application/manifest+json");
        response.end(manifest(file));
      });
    },
    generateBundle() {
      // 서버가 고친 파일을 견줄 바탕 (Neo.Web 의 AddNeoWebSettings)
      if (liveFiles().length > 0)
        this.emitFile({
          type: "asset",
          fileName: "settings.base.json",
          source: JSON.stringify(
            Object.fromEntries(liveFiles().map((file) => [basename(file), read(file)])),
          ),
        });
      const file = options.manifest;
      if (file) this.emitFile({ type: "asset", fileName: basename(file), source: manifest(file) });
    },
  };
}

/**
 * 화면 코드에 바로 적힌 글자를 찾는다 ("App.tsx:12 저장"). 문구는 카탈로그(*.ko.json)에 있어야 한다.
 * 설명 글(주석)과 테스트 파일은 보지 않는다. 앱의 테스트에서: `expect(hardcodedText("src")).toEqual([])`
 */
export function hardcodedText(folder: string, letters = /[가-힣]/): string[] {
  return readdirSync(folder, { recursive: true, encoding: "utf8" })
    .filter((file) => /\.[jt]sx?$/.test(file) && !/\.(test|d)\.[jt]sx?$/.test(file))
    .sort()
    .flatMap((file) => {
      const path = join(folder, file);
      const code = readFileSync(path, "utf8");
      const { program, errors } = parseSync(path, code);
      if (errors.length > 0) throw new Error(`${path}: ${errors[0]?.message}`);
      const found: string[] = [];
      const visit = (node: unknown) => {
        if (node === null || typeof node !== "object") return;
        if (Array.isArray(node)) return node.forEach(visit);
        const { type, value, start } = node as { type?: string; value?: unknown; start: number };
        const text =
          type === "TemplateElement" ? (value as { cooked: string | null }).cooked : value;
        if (
          (type === "Literal" || type === "JSXText" || type === "TemplateElement") &&
          typeof text === "string" &&
          letters.test(text)
        ) {
          const line = code.slice(0, start).split("\n").length;
          found.push(`${relative(folder, path).replaceAll("\\", "/")}:${line} ${text.trim()}`);
        }
        Object.values(node).forEach(visit);
      };
      visit(program);
      return found;
    });
}
