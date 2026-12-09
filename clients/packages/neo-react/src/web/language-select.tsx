import { useNeoI18n } from "../i18n";

/** 언어 고르기 (카탈로그에 있는 언어들). NeoI18nProvider 안에서 쓴다. */
export function LanguageSelect({ className }: { className?: string }) {
  const { t, locale, locales, setLocale } = useNeoI18n();
  return (
    <select
      aria-label={t("neo.ui.language")}
      value={locale}
      onChange={(e) => setLocale(e.target.value)}
      className={
        className ?? "rounded-neo border border-line bg-surface px-2 py-1 text-sm outline-none"
      }
    >
      {locales.map((l) => (
        <option key={l} value={l}>
          {l.toUpperCase()}
        </option>
      ))}
    </select>
  );
}
