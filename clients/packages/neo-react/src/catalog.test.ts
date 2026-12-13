import { describe, expect, it } from "vitest";
import en from "../../../../src/Framework/Core/Neo.Core/Localization/neo.en.json";
import ko from "../../../../src/Framework/Core/Neo.Core/Localization/neo.ko.json";
import { neoCatalogPrefixes, neoCatalogs } from "./catalog";

/** C# 쪽 neo.{ko,en}.json 에서 화면 패키지가 쓰는 키(neo.ui.* / neo.login.* / neo.dialog.*)만 고른다. */
function screenKeys(catalog: Record<string, string>): Record<string, string> {
  return Object.fromEntries(
    Object.entries(catalog).filter(([key]) => neoCatalogPrefixes.some((p) => key.startsWith(p))),
  );
}

describe("neoCatalogs", () => {
  it("matches the screen entries of the C# catalogs (Neo.Core/Localization)", () => {
    expect(neoCatalogs.ko).toEqual(screenKeys(ko));
    expect(neoCatalogs.en).toEqual(screenKeys(en));
  });
});
