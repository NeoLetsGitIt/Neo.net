import { useGetProductCategories, useGetProducts } from "@neo/adventureworks-api";
import { useNeoI18n } from "@neo/react";
import { Alert, Loading, Pager, Select, TextInput } from "@neo/react/web";
import { buttonClass } from "@neo/ui";
import { keepPreviousData } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useSearchParams } from "react-router";
import { formatUsd } from "../money";
import { useSession } from "../session";

const PAGE_SIZE = 15;

export function ProductListPage() {
  const { t } = useNeoI18n();
  const { user } = useSession();
  const [params, setParams] = useSearchParams();
  const q = params.get("q") ?? "";
  const categoryId = Number(params.get("category") ?? "") || undefined;
  const page = Number(params.get("page") ?? "1") || 1;
  const [search, setSearch] = useState(q);

  // 검색어·카테고리·쪽이 주소(?q=&category=&page=)에 있어서 새로고침·뒤로 가기·링크 공유가 된다.
  const categories = useGetProductCategories();
  const products = useGetProducts(
    { q: q || undefined, categoryId, page, size: PAGE_SIZE },
    { query: { placeholderData: keepPreviousData } },
  );

  const go = (next: { q?: string; category?: number | null; page?: number }) => {
    const query = next.q ?? q;
    const category = next.category === undefined ? categoryId : next.category;
    const p = next.page ?? 1;
    setParams({
      ...(query ? { q: query } : {}),
      ...(category ? { category: String(category) } : {}),
      ...(p > 1 ? { page: String(p) } : {}),
    });
  };

  return (
    <section className="space-y-6">
      <div className="flex items-center justify-between gap-4">
        <h1 className="text-2xl font-bold">
          {t("app.products.title")}
          {products.data && (
            <span className="ml-2 text-base font-normal text-muted">
              {t("app.products.count", products.data.totalCount)}
            </span>
          )}
        </h1>
        {user ? (
          <Link to="/products/new" className={buttonClass()}>
            {t("app.products.add")}
          </Link>
        ) : (
          <p className="text-sm text-muted">{t("app.products.login_to_edit")}</p>
        )}
      </div>

      <div className="grid gap-3 sm:grid-cols-[14rem_1fr]">
        <Select
          value={categoryId ?? ""}
          onChange={(e) => go({ category: Number(e.target.value) || null })}
          aria-label={t("app.product.category")}
        >
          <option value="">{t("app.products.all_categories")}</option>
          {categories.data?.map((c) => (
            <option key={c.id} value={c.id}>
              {c.name}
            </option>
          ))}
        </Select>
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
            placeholder={t("app.products.search")}
            aria-label={t("app.products.search")}
          />
        </form>
      </div>

      {products.isPending && <Loading>{t("app.common.loading")}</Loading>}
      {products.isError && <Alert message={t("app.common.api_error")} />}

      {products.data && (
        <>
          <ul className="divide-y divide-line rounded-neo border border-line bg-surface">
            {products.data.items.map((p) => (
              <li key={p.id}>
                <Link
                  to={`/products/${p.id}`}
                  className={`flex items-center gap-3 px-4 py-3 hover:bg-canvas ${p.sellEndDate ? "text-muted" : ""}`}
                >
                  <span className="flex-1">
                    <span className="font-medium">{p.name}</span>
                    {p.sellEndDate && (
                      <span className="ml-2 rounded bg-canvas px-1.5 py-0.5 text-xs">
                        {t("app.products.discontinued")}
                      </span>
                    )}
                    <span className="block text-xs text-muted">
                      {p.productNumber}
                      {p.categoryName && ` · ${p.categoryName} / ${p.subcategoryName}`}
                    </span>
                  </span>
                  <span className="w-24 text-right text-sm tabular-nums">
                    {formatUsd(p.listPrice)}
                  </span>
                </Link>
              </li>
            ))}
            {products.data.items.length === 0 && (
              <li className="px-4 py-6 text-center text-sm text-muted">
                {t("app.products.empty")}
              </li>
            )}
          </ul>

          <Pager
            page={products.data.page}
            totalPages={products.data.totalPages}
            onPageChange={(p) => go({ page: p })}
          />
        </>
      )}
    </section>
  );
}
