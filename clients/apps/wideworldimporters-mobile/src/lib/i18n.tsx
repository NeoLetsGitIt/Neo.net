import { NeoI18nProvider, useNeoI18n } from "@neo/react";
import { wideWorldImportersCatalogs } from "@neo/wideworldimporters-api/i18n";
import { getLocales } from "expo-localization";
import type { ReactNode } from "react";

/**
 * 기기 언어로 화면 문구(MAUI 앱과 같은 카탈로그)와 서버 메시지 언어를 고른다.
 * 실제 일은 @neo/react 의 NeoI18nProvider 가 한다 (웹과 같은 코드).
 */
export function I18nProvider({ children }: { children: ReactNode }) {
  return (
    <NeoI18nProvider
      catalogs={wideWorldImportersCatalogs}
      preferred={getLocales().map((l) => l.languageTag)}
      storageKey={null}
    >
      {children}
    </NeoI18nProvider>
  );
}

export const useI18n = useNeoI18n;
