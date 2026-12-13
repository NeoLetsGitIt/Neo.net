import { describe, expect, it } from "vitest";
import { createTranslator, format, mergeCatalogs, pickLocale } from "./index";

const catalogs = {
  ko: { "hero.delete_confirm": "'{0}' 을(를) 삭제할까요?", "only.ko": "한국어만" },
  en: { "hero.delete_confirm": "Delete '{0}'?" },
};

describe("translator", () => {
  it("formats C# style placeholders", () => {
    expect(format("{0} / {1} / {0}", ["a", 2])).toBe("a / 2 / a");
    expect(format("{{literal}} {0}", ["x"])).toBe("{literal} x");
    expect(format("{3}", ["x"])).toBe("{3}");
  });

  it("picks the preferred language and falls back like NeoText", () => {
    const en = createTranslator({ catalogs, preferred: ["en-US"] });
    expect(en.locale).toBe("en");
    expect(en.t("hero.delete_confirm", "Batman")).toBe("Delete 'Batman'?");
    expect(en.t("only.ko")).toBe("한국어만");
    expect(en.t("missing.key")).toBe("missing.key");

    expect(createTranslator({ catalogs, preferred: ["ja", undefined] }).locale).toBe("ko");
  });

  it("matches locales case-insensitively and merges catalogs", () => {
    expect(pickLocale(["EN_gb"], ["ko", "en"], "ko")).toBe("en");
    const merged = mergeCatalogs({ ko: { a: "1", b: "2" } }, { ko: { b: "3" }, en: { a: "x" } });
    expect(merged).toEqual({ ko: { a: "1", b: "3" }, en: { a: "x" } });
  });
});
