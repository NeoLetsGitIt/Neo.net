/** 화면의 문구. 모두 localization/cook.ko.json 에 있다. 언어를 더하려면 cook.en.json 을 만들어 여기에 더한다. */
import { createTranslator } from "@neo/i18n";
import app from "../app.json";
import ko from "../localization/cook.ko.json";

export type TextKey = keyof typeof ko;
const translator = createTranslator({ catalogs: { ko } });
export const { locale } = translator;
export const t = (key: TextKey, ...args: (string | number)[]) => translator.t(key, ...args);
export const appName = t(app.name as TextKey);
