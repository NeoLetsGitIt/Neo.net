import { useNeoI18n } from "@neo/react";
import { Alert, Loading, Pager, TextInput } from "@neo/react/web";
import { useGetItems } from "@neo/starter-api";
import { buttonClass } from "@neo/ui";
import { keepPreviousData } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useSearchParams } from "react-router";
import { useSession } from "../session";

const PAGE_SIZE = 20;

export function ItemsPage() {
  const { t } = useNeoI18n();
  const { user } = useSession();
  const [params, setParams] = useSearchParams();
  const q = params.get("q") ?? "";
  const page = Number(params.get("page") ?? "1") || 1;
  const [search, setSearch] = useState(q);

  // 검색어·쪽이 주소(?q=&page=)에 있어서 새로고침·뒤로 가기·링크 공유가 된다.
  const items = useGetItems(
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
        <h1 className="text-2xl font-bold">{t("app.items.title")}</h1>
        {user ? (
          <Link to="/items/new" className={buttonClass()}>
            {t("app.items.add")}
          </Link>
        ) : (
          <p className="text-sm text-muted">{t("app.items.login_to_edit")}</p>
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
          placeholder={t("app.items.search")}
          aria-label={t("app.items.search")}
        />
      </form>

      {items.isPending && <Loading>{t("app.common.loading")}</Loading>}
      {items.isError && <Alert message={t("app.common.api_error")} />}

      {items.data && (
        <>
          <ul className="divide-y divide-line rounded-neo border border-line bg-surface">
            {items.data.items.map((item) => (
              <li key={item.id}>
                <Link to={`/items/${item.id}`} className="flex items-center gap-3 px-4 py-3 hover:bg-canvas">
                  <span className="font-medium">{item.name}</span>
                  <span className="flex-1 truncate text-sm text-muted">{item.description}</span>
                </Link>
              </li>
            ))}
            {items.data.items.length === 0 && (
              <li className="px-4 py-6 text-center text-sm text-muted">{t("app.items.empty")}</li>
            )}
          </ul>

          <Pager page={items.data.page} totalPages={items.data.totalPages} onPageChange={(p) => go({ page: p })} />
        </>
      )}
    </section>
  );
}
