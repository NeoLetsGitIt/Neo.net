import type { Catalogs } from "@neo/i18n";
// 앱 화면 문구는 MAUI 앱과 같은 카탈로그를 쓴다 — 한 곳(Neo.WideWorldImporters.App/Localization)만 고치면 세 앱에 반영된다.
import en from "../../../../src/Services/WideWorldImporters/Neo.WideWorldImporters.App/Localization/wideworldimporters-mobile.en.json";
import ko from "../../../../src/Services/WideWorldImporters/Neo.WideWorldImporters.App/Localization/wideworldimporters-mobile.ko.json";

export const wideWorldImportersCatalogs: Catalogs = { ko, en };
