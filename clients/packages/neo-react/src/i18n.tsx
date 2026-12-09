import { configureNeoClient } from "@neo/client";
import { type Catalogs, createTranslator, mergeCatalogs, type Translator } from "@neo/i18n";
import { QueryClientContext } from "@tanstack/react-query";
import { createContext, type ReactNode, useCallback, useContext, useMemo, useState } from "react";
import { neoCatalogs } from "./catalog";

/** 번역기 + 언어 바꾸기. */
export interface NeoI18n extends Translator {
  /** 언어를 바꾸고(저장소에 기억), 서버 메시지도 새 언어로 받도록 캐시된 조회를 다시 불러온다. */
  setLocale(locale: string): void;
}

export interface NeoI18nProviderProps {
  /** 앱 화면 문구 카탈로그 (보통 생성된 <서비스>-api/i18n). 프레임워크 문구(neo.ui.*)는 자동으로 합쳐진다. */
  catalogs: Catalogs;
  /**
   * 고를 언어 후보. 기본은 브라우저 언어(navigator.languages).
   * 모바일은 expo-localization 의 getLocales().map(l => l.languageTag) 를 넘긴다.
   */
  preferred?: readonly (string | null | undefined)[];
  /** 언어를 고정한다 (테스트, 설정 화면 미리보기). */
  locale?: string;
  /** 기본(대체) 언어. 기본 "ko". */
  fallbackLocale?: string;
  /** 고른 언어를 기억할 localStorage 키. null 이면 기억하지 않는다. 기본 "neo.lang". */
  storageKey?: string | null;
  children: ReactNode;
}

interface StorageLike {
  getItem(key: string): string | null;
  setItem(key: string, value: string): void;
}

const NeoI18nContext = createContext<NeoI18n | null>(null);

function storage(): StorageLike | undefined {
  try {
    return (globalThis as { localStorage?: StorageLike }).localStorage;
  } catch {
    return undefined; // 사생활 보호 모드 등에서 접근 자체가 막힐 수 있다.
  }
}

function browserLanguages(): readonly string[] {
  return (
    (globalThis as { navigator?: { languages?: readonly string[] } }).navigator?.languages ?? []
  );
}

/**
 * 화면 문구와 서버 메시지 언어를 함께 정한다 — Blazor 의 NeoText + 요청 언어 미들웨어에 해당한다.
 * <code>
 * <QueryClientProvider client={queryClient}>
 *   <NeoI18nProvider catalogs={ordersCatalogs}>
 *     <App />
 * </code>
 * - @neo/client 요청에 Accept-Language 를 붙여 서버 검증 메시지도 같은 언어로 받는다.
 * - 웹에서는 &lt;html lang&gt; 을 맞추고 고른 언어를 localStorage 에 기억한다.
 * - QueryClientProvider 안에 있으면 언어를 바꿀 때 조회를 다시 불러온다 (없어도 동작한다).
 */
export function NeoI18nProvider({
  catalogs,
  preferred,
  locale: forced,
  fallbackLocale = "ko",
  storageKey = "neo.lang",
  children,
}: NeoI18nProviderProps) {
  const queryClient = useContext(QueryClientContext);
  const [chosen, setChosen] = useState<string | undefined>(() => {
    if (forced) return forced;
    if (!storageKey) return undefined;
    try {
      return storage()?.getItem(storageKey) ?? undefined;
    } catch {
      return undefined;
    }
  });

  const merged = useMemo(() => mergeCatalogs(neoCatalogs, catalogs), [catalogs]);
  // preferred 는 렌더마다 새 배열일 수 있으므로 내용(문자열)으로 비교한다.
  const preferredKey = (preferred ?? browserLanguages()).filter(Boolean).join("|");
  const translator = useMemo(
    () =>
      createTranslator({
        catalogs: merged,
        fallbackLocale,
        preferred: [chosen, ...preferredKey.split("|")],
      }),
    [merged, fallbackLocale, chosen, preferredKey],
  );

  // 첫 조회부터 같은 언어로 보내야 하므로 렌더 중에 설정한다 (같은 값을 여러 번 써도 무해하다).
  configureNeoClient({ getLanguage: () => translator.locale });
  const root = (globalThis as { document?: { documentElement?: { lang: string } } }).document
    ?.documentElement;
  if (root) root.lang = translator.locale;

  const setLocale = useCallback(
    (next: string) => {
      if (storageKey) {
        try {
          storage()?.setItem(storageKey, next);
        } catch {
          // 기억하지 못해도 현재 화면에서는 바뀐다.
        }
      }
      setChosen(next);
      void queryClient?.invalidateQueries();
    },
    [queryClient, storageKey],
  );

  const value = useMemo<NeoI18n>(() => ({ ...translator, setLocale }), [translator, setLocale]);
  return <NeoI18nContext.Provider value={value}>{children}</NeoI18nContext.Provider>;
}

/** 현재 번역기. NeoI18nProvider 안에서만 쓴다. */
export function useNeoI18n(): NeoI18n {
  const value = useContext(NeoI18nContext);
  if (!value) throw new Error("NeoI18nProvider 가 없습니다");
  return value;
}

const defaultTranslator = createTranslator({ catalogs: neoCatalogs });

/**
 * 프레임워크 컴포넌트용: NeoI18nProvider 가 있으면 그 번역기, 없으면 기본(한국어) 프레임워크 문구.
 * 앱 코드는 useNeoI18n 을 쓴다.
 */
export function useNeoText(): Translator["t"] {
  return useContext(NeoI18nContext)?.t ?? defaultTranslator.t;
}
