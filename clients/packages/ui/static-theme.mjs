import { readdirSync, readFileSync } from "node:fs";
import { dirname, relative, resolve } from "node:path";

/** 별칭 → 토큰. Neo.Core 의 NeoTheme.Aliases 와 같다. */
const aliases = {
  background: ["ground"],
  text: ["ink"],
  muted: ["ink-muted"],
  border: ["line"],
  "primary-hover": ["primary-hover", "primary-edge"],
  warning: ["warning", "rarity-legendary"],
};
const ranges = {
  latin:
    "U+0-FF, U+131, U+152-153, U+2BB-2BC, U+2C6, U+2DA, U+2DC, U+2000-206F, U+20AC, U+2122, U+2191, U+2193, U+2212, U+2215",
  korean: "U+1100-11FF, U+3000-30FF, U+3130-318F, U+AC00-D7A3, U+FF00-FFEF",
};
const slug = (name) => name.toLowerCase().replaceAll(" ", "-");
const stack = (names) => [...names.map((n) => `"${n}"`), "system-ui", "sans-serif"].join(", ");

/** 테마 JSON 을 CSS 로. 서버의 /neo/theme.css 와 같은 변수를 낸다 (NeoTheme.ToCssDeclarations). */
export function themeCss(theme, fontFiles = [], fontUrl = (file) => file) {
  const colors = { ...theme.colors };
  for (const [name, sources] of Object.entries(aliases)) {
    colors[name] = theme.colors[sources.find((s) => s in theme.colors)];
  }
  const faces = fontFiles.map((file) => {
    const [, family, subset, weight] = /^(.+)-(latin|korean)-(\d+)-normal\.woff2$/.exec(file);
    const name = [...theme.fonts.display, ...theme.fonts.text].find((n) => slug(n) === family);
    return `@font-face {
  font-family: "${name}";
  src: url("${fontUrl(file)}") format("woff2");
  font-weight: ${weight};
  font-display: swap;
  unicode-range: ${ranges[subset]};
}`;
  });
  return `${faces.join("\n")}
:root {
  color-scheme: ${theme.scheme};
  --neo-theme: ${theme.name};
${Object.entries(colors)
  .map(([name, value]) => `  --neo-color-${name}: ${value};`)
  .join("\n")}
${Object.entries(theme.radius)
  .map(([name, value]) => `  --neo-radius-${name}: ${value}px;`)
  .join("\n")}
  --neo-radius: ${theme.radius.md}px;
  --neo-edge-depth: ${theme.edgeDepth}px;
  --neo-shadow-float: ${theme.shadow};
  --neo-font-display: ${stack(theme.fonts.display)};
  --neo-font-display-weight: ${theme.fonts.displayWeight};
  --neo-font-text: ${stack(theme.fonts.text)};
}
`;
}

/**
 * Vite 플러그인: CSS 의 `@neo-theme;` 줄을 테마 변수와 글꼴로 바꾼다.
 * 서버(/neo/theme.css)가 없는 정적 웹에서 프레임워크 테마를 쓸 때. 테마는 빌드할 때 정해진다.
 * @param {{ theme: string, fonts: string, families?: string[] }} options 테마 JSON 의 경로, 글꼴 폴더, 실을 글꼴 (기본: 제목 글꼴 하나)
 */
export function neoStaticTheme({ theme, fonts, families }) {
  const file = resolve(theme);
  const folder = resolve(fonts);
  return {
    name: "neo-static-theme",
    enforce: "pre",
    // 개발 서버가 작업 폴더 밖의 글꼴도 내주게 한다
    config: (config) => ({
      server: { fs: { allow: [folder, resolve(config.root ?? ".", "../..")] } },
    }),
    transform(code, id) {
      if (!id.split("?")[0].endsWith(".css") || !code.includes("@neo-theme;")) return null;
      this.addWatchFile(file);
      const data = JSON.parse(readFileSync(file, "utf8"));
      const wanted = (families ?? data.fonts.display.slice(0, 1)).map(slug);
      const files = readdirSync(folder).filter((name) =>
        wanted.some(
          (w) => name.startsWith(`${w}-`) && /-(latin|korean)-\d+-normal\.woff2$/.test(name),
        ),
      );
      const from = relative(dirname(id.split("?")[0]), folder).replaceAll("\\", "/");
      const css = themeCss(data, files, (name) => `${from}/${name}`);
      return { code: code.replace("@neo-theme;", () => css), map: null };
    },
  };
}
