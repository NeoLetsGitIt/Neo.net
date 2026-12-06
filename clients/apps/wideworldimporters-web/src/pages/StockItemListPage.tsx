import { useNeoI18n } from "@neo/react";
import { Alert, Loading, Pager, Select, TextInput } from "@neo/react/web";
import { buttonClass } from "@neo/ui";
import { useGetStockItemLookups, useGetStockItems } from "@neo/wideworldimporters-api";
import { keepPreviousData } from "@tanstack/react-query";
import { useState } from "react";
import { Link, useSearchParams } from "react-router";
import { useSession } from "../session";

const PAGE_SIZE = 15;

export function StockItemListPage() {
  const { t, locale } = useNeoI18n();
  const { user } = useSession();
  const [params, setParams] = useSearchParams();
  const q = params.get("q") ?? "";
  const supplierId = Number(params.get("supplier") ?? "") || undefined;
  const page = Number(params.get("page") ?? "1") || 1;
  const [search, setSearch] = useState(q);
  const number = new Intl.NumberFormat(locale, {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  });

  // 검색어·공급업체·쪽이 주소(?q=&supplier=&page=)에 있어서 새로고침·뒤로 가기·링크 공유가 된다.
  const lookups = useGetStockItemLookups();
  const items = useGetStockItems(
    { q: q || undefined, supplierId, page, size: PAGE_SIZE },
    { query: { placeholderData: keepPreviousData } },
  );

  const go = (next: { q?: string; supplier?: number | null; page?: number }) => {
    const query = next.q ?? q;
    const supplier = next.supplier === undefined ? supplierId : next.supplier;
    const p = next.page ?? 1;
    setParams({
      ...(query ? { q: query } : {}),
      ...(supplier ? { supplier: String(supplier) } : {}),
      ...(p > 1 ? { page: String(p) } : {}),
    });
  };

  return (
    <section className="space-y-6">
      <div className="flex items-center justify-between gap-4">
        <h1 className="text-2xl font-bold">
          {t("app.stock.title")}
          {items.data && (
            <span className="ml-2 text-base font-normal text-muted">
              {t("app.stock.count", items.data.totalCount)}
            </span>
          )}
        </h1>
        {user ? (
          <Link to="/stock-items/new" className={buttonClass()}>
            {t("app.stock.add")}
          </Link>
        ) : (
          <p className="text-sm text-muted">{t("app.stock.login_to_edit")}</p>
        )}
      </div>

      <div className="grid gap-3 sm:grid-cols-[16rem_1fr]">
        <Select
          value={supplierId ?? ""}
          onChange={(e) => go({ supplier: Number(e.target.value) || null })}
          aria-label={t("app.item.supplier")}
        >
          <option value="">{t("app.stock.all_suppliers")}</option>
          {lookups.data?.suppliers.map((s) => (
            <option key={s.id} value={s.id}>
              {s.name}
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
            placeholder={t("app.stock.search")}
            aria-label={t("app.stock.search")}
          />
        </form>
      </div>

      {items.isPending && <Loading>{t("app.common.loading")}</Loading>}
      {items.isError && <Alert message={t("app.common.api_error")} />}

      {items.data && (
        <>
          <ul className="divide-y divide-line rounded-neo border border-line bg-surface">
            {items.data.items.map((s) => (
              <li key={s.id}>
                <Link
                  to={`/stock-items/${s.id}`}
                  className="flex items-center gap-3 px-4 py-3 hover:bg-canvas"
                >
                  <span className="flex-1">
                    <span className="font-medium">{s.name}</span>
                    {s.isChillerStock && (
                      <span className="ml-2 rounded bg-canvas px-1.5 py-0.5 text-xs text-primary">
                        {t("app.stock.chiller")}
                      </span>
                    )}
                    <span className="block text-xs text-muted">
                      {s.supplierName}
                      {s.brand && ` · ${s.brand}`}
                      {s.colorName && ` · ${s.colorName}`}
                    </span>
                  </span>
                  <span className="w-24 text-right text-sm tabular-nums">
                    {number.format(s.unitPrice)}
                  </span>
                </Link>
              </li>
            ))}
            {items.data.items.length === 0 && (
              <li className="px-4 py-6 text-center text-sm text-muted">{t("app.stock.empty")}</li>
            )}
          </ul>

          <Pager
            page={items.data.page}
            totalPages={items.data.totalPages}
            onPageChange={(p) => go({ page: p })}
          />
        </>
      )}
    </section>
  );
}
