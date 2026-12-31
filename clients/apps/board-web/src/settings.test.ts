import { join } from "node:path";
import { hardcodedText } from "@neo/settings";
import { expect, it } from "vitest";
import { appNames } from "../../board-app/app-names.mjs";

it("화면의 글은 모두 문구 파일에 있다", () => {
  expect(hardcodedText(join(import.meta.dirname))).toEqual([]);
});

it("설치하는 앱의 이름은 문구 파일의 이름과 같다 (다르면 node clients/apps/board-app/app-names.mjs)", () => {
  expect(appNames()).toEqual([]);
});
