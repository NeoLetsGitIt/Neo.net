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

/**
 * Vite 플러그인.
 * - `import rules from "../rules.json"` 의 JSON 에 설명(//)을 쓸 수 있다.
 * - `checks`: 파일마다 검사. 잘못된 곳이 있으면 개발 서버와 빌드가 그 항목을 알리고 멈춘다.
 * - `app`: index.html 의 {{name}} · {{shortName}} · {{description}} · {{themeColor}} 를 app.json 의 값으로 바꾼다.
 * - `manifest`: 홈 화면에 설치하는 앱의 manifest. 같은 자리표시자를 쓰고, 빌드하면 파일 이름 그대로 맨 위에 놓인다.
 * - `texts`: 기본 언어의 문구 파일. app.json 의 name · shortName · description 은 여기서 찾을 문구 코드다. 없는 코드면 멈춘다.
 */
export function neoSettings(options: {
  app?: string;
  texts?: string;
  manifest?: string;
  // biome-ignore lint/suspicious/noExplicitAny: 파일의 모양은 검사하는 쪽이 안다
  checks?: Record<string, (value: any) => string[]>;
}): Plugin {
  let root = process.cwd();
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
  return {
    name: "neo-settings",
    enforce: "pre",
    configResolved(config) {
      root = config.root;
    },
    transform(code, id) {
      if (!id.endsWith(".json")) return null;
      const value = parse(code, id);
      for (const [file, check] of Object.entries(options.checks ?? {})) {
        if (resolve(root, file) !== resolve(id)) continue;
        const problems = check(value);
        if (problems.length > 0)
          throw new Error(`${file} 의 값이 잘못되었습니다.\n- ${problems.join("\n- ")}`);
      }
      return { code: JSON.stringify(value), map: null };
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
