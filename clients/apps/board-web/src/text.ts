/** 화면의 문구. 모두 localization/board-web.ko.json 에 있다 (게임 이름 · 규칙 · 게임 기록은 서버의 board.ko.json). 언어를 더하려면 board-web.en.json 을 만들어 여기에 더한다. */
import { createTranslator } from "@neo/i18n";
import app from "../app.json";
import ko from "../localization/board-web.ko.json";

export type TextKey = keyof typeof ko;
const translator = createTranslator({ catalogs: { ko } });
/** 값이 없는 자리(undefined · false)는 비워 둔다 — JSX 와 같다. */
export const t = (key: TextKey, ...args: (string | number | false | null | undefined)[]) =>
  translator.t(key, ...args.map((arg) => (arg === false ? "" : (arg ?? ""))));
export const appName = t(app.name as TextKey);
