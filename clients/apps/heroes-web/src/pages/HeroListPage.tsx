import { useGetHeroes } from "@neo/heroes-api";
import { useNeoI18n } from "@neo/react";
import { Alert, Loading, Pager, TextInput } from "@neo/react/web";
import { buttonClass } from "@neo/ui";
import { keepPreviousData } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useSearchParams } from "react-router";
import { useSession } from "../session";

const PAGE_SIZE = 10;

export function HeroListPage() {
  const { t } = useNeoI18n();
  const { user } = useSession();
  const [params, setParams] = useSearchParams();
  const q = params.get("q") ?? "";
  const page = Number(params.get("page") ?? "1") || 1;
  const [search, setSearch] = useState(q);

  // 검색어·쪽이 주소(?q=&page=)에 있어서 새로고침·뒤로 가기·링크 공유가 된다.
  const heroes = useGetHeroes(
    { q: q || undefined, page, size: PAGE_SIZE },
    { query: { placeholderData: keepPreviousData } },
  );

  const go = (next: { q?: string; page?: number }) => {
    const query = next.q ?? q;
    const p = next.page ?? 1;
    setParams({ ...(query ? { q: query } : {}), ...(p > 1 ? { page: String(p) } : {}) });
  };

  return (
    <section className="space-y-6">
      <div className="flex items-center justify-between gap-4">
        <h1 className="text-2xl font-bold">{t("app.heroes.title")}</h1>
        {user ? (
          <Link to="/heroes/new" className={buttonClass()}>
            {t("app.heroes.add")}
          </Link>
        ) : (
          <p className="text-sm text-muted">{t("app.heroes.login_to_edit")}</p>
        )}
      </div>

      <form
        onSubmit={(e) => {
          e.preventDefault();
          go({ q: search.trim() });
        }}
      >
        <TextInput
          type="search"
          value={search}
          onChange={(e) => setSearch(e.target.value)}
          placeholder={t("app.heroes.search")}
          aria-label={t("app.heroes.search")}
        />
      </form>

      {heroes.isPending && <Loading>{t("app.common.loading")}</Loading>}
      {heroes.isError && <Alert message={t("app.common.api_error")} />}

      {heroes.data && (
        <>
          <ul className="divide-y divide-line rounded-neo border border-line bg-surface">
            {heroes.data.items.map((hero) => (
              <li key={hero.id}>
                <Link
                  to={`/heroes/${hero.id}`}
                  className="flex items-center gap-3 px-4 py-3 hover:bg-canvas"
                >
                  <span className="flex-1 font-medium">{hero.heroName}</span>
                  <span className="text-sm text-muted">
                    {[hero.firstName, hero.lastName].filter(Boolean).join(" ")}
                  </span>
                  <span className="w-20 text-right text-sm text-muted">{hero.comicName}</span>
                </Link>
              </li>
            ))}
            {heroes.data.items.length === 0 && (
              <li className="px-4 py-6 text-center text-sm text-muted">{t("app.heroes.empty")}</li>
            )}
          </ul>

          <Pager
            page={heroes.data.page}
            totalPages={heroes.data.totalPages}
            onPageChange={(p) => go({ page: p })}
          />
        </>
      )}
    </section>
  );
}
