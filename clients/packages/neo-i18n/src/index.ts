/**
 * Neo 문구 카탈로그(*.ko.json / *.en.json)를 TS 화면에서 그대로 쓴다.
 *
 * 카탈로그는 C# 쪽(NeoText, MAUI 앱)과 같은 파일이다: 평평한 키 → 문구, 자리표시자는 {0}, {1} ….
 * 그래서 i18next 같은 큰 라이브러리 대신 이 작은 번역기를 쓴다 (자리표시자 형식을 바꿀 필요가 없다).
 */

export type Catalog = Readonly<Record<string, string>>;
export type Catalogs = Readonly<Record<string, Catalog>>;

export interface Translator {
  readonly locale: string;
  readonly locales: readonly string[];
  /** 키의 문구. 현재 언어에 없으면 기본 언어, 그래도 없으면 키를 그대로 돌려준다 (C# NeoText 와 같은 규칙). */
  t(key: string, ...args: ReadonlyArray<string | number>): string;
  has(key: string): boolean;
}

export interface TranslatorOptions {
  /** 언어별 카탈로그. 같은 언어의 여러 파일은 mergeCatalogs 로 합친다. */
  catalogs: Catalogs;
  /** 기본(대체) 언어. Neo 의 기본은 한국어. */
  fallbackLocale?: string;
  /** 처음 고를 언어 (예: navigator.language, expo-localization). 지원하지 않으면 fallbackLocale. */
  preferred?: readonly (string | undefined | null)[];
}

export function createTranslator({
  catalogs,
  fallbackLocale = "ko",
  preferred = [],
}: TranslatorOptions): Translator {
  const locales = Object.keys(catalogs);
  const locale = pickLocale(preferred, locales, fallbackLocale);
  const current = catalogs[locale] ?? {};
  const fallback = catalogs[fallbackLocale] ?? {};

  return {
    locale,
    locales,
    t: (key, ...args) => format(current[key] ?? fallback[key] ?? key, args),
    has: (key) => key in current || key in fallback,
  };
}

/** "en-US" → "en" 처럼 언어 부분으로도 맞춰 본다. */
export function pickLocale(
  preferred: readonly (string | undefined | null)[],
  supported: readonly string[],
  fallbackLocale: string,
): string {
  for (const candidate of preferred) {
    if (!candidate) continue;
    const lower = candidate.toLowerCase();
    const exact = supported.find((s) => s.toLowerCase() === lower);
    if (exact) return exact;
    const language = lower.split(/[-_]/)[0];
    const partial = supported.find((s) => s.toLowerCase() === language);
    if (partial) return partial;
  }
  return fallbackLocale;
}

/** C# string.Format 과 같은 {0} 자리표시자. "{{" 와 "}}" 는 중괄호 문자. */
export function format(template: string, args: ReadonlyArray<string | number>): string {
  if (args.length === 0) return template;
  return template.replace(/\{\{|\}\}|\{(\d+)\}/g, (match, index?: string) => {
    if (match === "{{") return "{";
    if (match === "}}") return "}";
    const value = args[Number(index)];
    return value === undefined ? match : String(value);
  });
}

/** 같은 언어의 카탈로그 여러 개(공통 + 서비스)를 합친다. 뒤의 것이 이긴다. */
export function mergeCatalogs(...sources: Catalogs[]): Catalogs {
  const merged: Record<string, Record<string, string>> = {};
  for (const source of sources) {
    for (const [locale, catalog] of Object.entries(source)) {
      merged[locale] = { ...merged[locale], ...catalog };
    }
  }
  return merged;
}
