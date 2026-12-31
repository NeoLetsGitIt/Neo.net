import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { build } from "vite";
import { afterAll, expect, test, vi } from "vitest";
import { between, hardcodedText, neoSettings, readSettings, ruleProblems, whole } from "./index";

const root = mkdtempSync(join(tmpdir(), "neo-settings-"));
afterAll(() => rmSync(root, { recursive: true, force: true }));
const write = (name: string, text: string) => writeFileSync(join(root, name), text);

const ranges = { "coins.rate": between(0, 1), "coins.prices.*": whole(1, 1000) };

test("범위를 벗어난 값, 이름을 잘못 적은 항목을 항목 이름으로 알린다", () => {
  expect(ruleProblems({ coins: { rate: 0.4, prices: [10, 20] } }, ranges)).toEqual([]);
  expect(ruleProblems({ coins: { rate: -3, prices: [10, 0.5, 1.5] } }, ranges)).toEqual([
    "coins.rate: 0 이상 1 이하여야 합니다 (지금 -3)",
    "coins.prices.1: 1 이상 1000 이하여야 합니다 (지금 0.5)",
    "coins.prices.2: 정수여야 합니다 (지금 1.5)",
  ]);
  expect(ruleProblems({ coins: { rat: 0.4, prices: ["10"] } }, ranges)).toEqual([
    "coins.rat: 범위를 정하지 않은 값입니다",
    'coins.prices.0: 1 이상 1000 이하여야 합니다 (지금 "10")',
    "coins.rate: 값이 없습니다",
  ]);
});

test("빌드가 문구 코드로 앱 이름을 찾아 넣고, 설명이 있는 값을 읽고, 잘못된 값이면 멈춘다", async () => {
  write("app.json", '{ "name": "app.name" } // 문구 코드');
  write("shop.ko.json", '{ "app.name": "빵 & 밥" } // 앱 이름');
  write("index.html", '<title>{{name}}</title><script type="module" src="./main.js"></script>');
  write("main.js", 'import rules from "./rules.json"; console.log(rules.coins.rate, rules.link);');
  const run = async (rate: number) => {
    write("rules.json", `{ /* 코인 */ "coins": { "rate": ${rate} }, "link": "http://a//b" }`);
    const plugin = neoSettings({
      app: "app.json",
      texts: "shop.ko.json",
      checks: { "rules.json": (rules) => ruleProblems(rules, { "coins.rate": between(0, 1) }) },
    });
    const built = await build({
      root,
      configFile: false,
      logLevel: "silent",
      build: { write: false },
      plugins: [plugin],
    });
    if (!("output" in built)) throw new Error("결과가 하나여야 한다");
    return built.output.map((o) => (o.type === "chunk" ? o.code : String(o.source))).join("\n");
  };
  const output = await run(0.25);
  expect(output).toContain("<title>빵 &amp; 밥</title>");
  expect(output).toMatch(/0?\.25/);
  expect(output).toContain("http://a//b");
  await expect(run(2)).rejects.toThrow("coins.rate: 0 이상 1 이하여야 합니다 (지금 2)");
  expect(readSettings(join(root, "app.json"))).toEqual({ name: "app.name" });
  write("shop.ko.json", "{}");
  await expect(run(0.25)).rejects.toThrow('문구 코드 "app.name" 이 shop.ko.json 에 없습니다');
});

test("빌드한 화면이 열릴 때 서버의 새 값을 쓰고, 답이 없거나 모양이 다르면 빌드할 때의 값을 쓴다", async () => {
  vi.stubEnv("VITEST", "");
  const base = {
    "rules.json": { coins: { rate: 0.5, prices: [1, 2] }, duel: { goal: 5 } },
    "live.ko.json": { "app.name": "빵집", save: "저장" },
  };
  write("app.json", '{ "name": "app.name" }');
  write("rules.json", `${JSON.stringify(base["rules.json"])} // 값`);
  write("live.ko.json", JSON.stringify(base["live.ko.json"]));
  write("index.html", '<title>{{name}}</title><script type="module" src="./live.js"></script>');
  write("server.js", 'export const serverUrl = () => "";');
  write(
    "live.js",
    'import rules, { duel } from "./rules.json"; import ko from "./live.ko.json"; globalThis.seen = { rules, duel, ko };',
  );
  const built = await build({
    root,
    configFile: false,
    logLevel: "silent",
    base: "/app/",
    build: { write: false, modulePreload: false },
    plugins: [
      neoSettings({
        app: "app.json",
        texts: "live.ko.json",
        live: ["rules.json", "live.ko.json"],
        server: "server.js#serverUrl",
      }),
    ],
  });
  vi.unstubAllEnvs();
  if (!("output" in built)) throw new Error("결과가 하나여야 한다");
  const code = built.output.find((o) => o.type === "chunk")?.code ?? "";
  const asset = built.output.find((o) => o.fileName === "settings.base.json");
  expect(JSON.parse(String(asset?.type === "asset" && asset.source))).toEqual(base);

  const seen = globalThis as { seen?: unknown };
  const open = async (answer: () => Response) => {
    const page = { title: "빵집" };
    const fetched = vi.fn(async (_: string) => answer());
    vi.stubGlobal("document", page);
    vi.stubGlobal("fetch", fetched);
    await import(
      /* @vite-ignore */ `data:text/javascript,${encodeURIComponent(code)}//${Math.random()}`
    );
    expect(fetched.mock.calls[0]?.[0]).toBe("/app/settings.json");
    vi.unstubAllGlobals();
    return { page, ...(seen.seen as object) };
  };
  const { "rules.json": rules, "live.ko.json": ko } = base;
  const asBuilt = { page: { title: "빵집" }, rules, duel: rules.duel, ko };
  expect(await open(() => new Response(null, { status: 204 }))).toEqual(asBuilt);
  expect(
    await open(() => new Response("<html>", { headers: { "content-type": "text/html" } })),
  ).toEqual(asBuilt);
  expect(
    await open(() => {
      throw new TypeError("offline");
    }),
  ).toEqual(asBuilt);
  const next = {
    "rules.json": { coins: { rate: "많이", prices: [3], more: 1 }, duel: { goal: 7 } },
    "live.ko.json": { "app.name": "떡집", extra: "x" },
  };
  expect(await open(() => Response.json(next))).toEqual({
    page: { title: "떡집" },
    rules: { coins: { rate: 0.5, prices: [3] }, duel: { goal: 7 } },
    duel: { goal: 7 },
    ko: { "app.name": "떡집", save: "저장" },
  });
});

test("화면 코드에 적힌 글자만 찾고 주석은 넘어간다", () => {
  write(
    "Screen.tsx",
    [
      "// 설명",
      'const a = <p title="제목">{/* 설명 */}본문</p>;',
      // biome-ignore lint/suspicious/noTemplateCurlyInString: 검사할 코드다
      "const b = `${a}개`;",
      'const c = "ok" as const;',
    ].join("\n"),
  );
  expect(hardcodedText(root)).toEqual([
    "Screen.tsx:2 제목",
    "Screen.tsx:2 본문",
    "Screen.tsx:3 개",
  ]);
});
