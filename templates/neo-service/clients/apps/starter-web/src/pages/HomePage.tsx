import { useNeoI18n } from "@neo/react";

/** 첫 화면 — 서비스 화면을 여기서부터 만든다 (목록 · 편집 화면은 생성된 TanStack Query 훅 @neo/starter-api 를 쓴다). */
export function HomePage() {
  const { t } = useNeoI18n();
  return (
    <section className="space-y-2">
      <h1 className="text-2xl font-bold">{t("app.home.title")}</h1>
      <p className="text-muted">{t("app.home.text")}</p>
    </section>
  );
}
