import { readdirSync, readFileSync } from "node:fs";
import { themeCss } from "@neo/ui/static-theme";
import { expect, test } from "vitest";

const framework = "../../../src/Framework";
const themes = `${framework}/Core/Neo.Core/Theming/Themes`;
const theming = `${framework}/Presentation/Neo.Web/Theming`;

test("프레임워크의 모든 테마가 빠진 값 없이 CSS 변수가 된다", () => {
  const files = readdirSync(themes).filter((file) => file.endsWith(".json"));
  expect(files).toContain("neon-rain.json");
  for (const file of files) {
    const css = themeCss(JSON.parse(readFileSync(`${themes}/${file}`, "utf8")));
    expect(css, file).not.toMatch(/undefined|NaN|\[object/);
    expect(css, file).toMatch(/--neo-color-primary-hover: \S/);
  }
});

test("글꼴은 서버가 내는 것과 같은 글자 범위로 실린다", () => {
  const theme = JSON.parse(readFileSync(`${themes}/neon-rain.json`, "utf8"));
  const css = themeCss(theme, [
    "do-hyeon-korean-400-normal.woff2",
    "do-hyeon-latin-400-normal.woff2",
  ]);
  const server = readFileSync(`${theming}/NeoTheming.cs`, "utf8");
  const ranges = [...css.matchAll(/unicode-range: (.+);/g)].map((m) => m[1] ?? "");
  expect(ranges).toHaveLength(2);
  for (const range of ranges) expect(server).toContain(range);
  expect(css).toContain('font-family: "Do Hyeon"');
});
