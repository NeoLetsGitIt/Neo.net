import { useNeoI18n, useServerErrors } from "@neo/react";
import { Alert, Field, Loading, Select, TextInput } from "@neo/react/web";
import { Button } from "@neo/ui";
import {
  type SaveStockItemRequest,
  type StockItemDto,
  useCreateStockItem,
  useDeleteStockItem,
  useGetStockItem,
  useGetStockItemLookups,
  useUpdateStockItem,
} from "@neo/wideworldimporters-api";
import { useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { isStockItemsQuery, useSession } from "../session";

const empty: SaveStockItemRequest = {
  name: "",
  supplierId: 0,
  colorId: null,
  brand: "",
  size: "",
  leadTimeDays: 7,
  quantityPerOuter: 1,
  isChillerStock: false,
  taxRate: 15,
  unitPrice: 0,
  recommendedRetailPrice: null,
};

const toForm = (s: StockItemDto): SaveStockItemRequest => ({
  name: s.name,
  supplierId: s.supplierId,
  colorId: s.colorId ?? null,
  brand: s.brand ?? "",
  size: s.size ?? "",
  leadTimeDays: s.leadTimeDays,
  quantityPerOuter: s.quantityPerOuter,
  isChillerStock: s.isChillerStock,
  taxRate: s.taxRate,
  unitPrice: s.unitPrice,
  recommendedRetailPrice: s.recommendedRetailPrice ?? null,
});

type TextKey = "name" | "brand" | "size";
type NumberKey = "leadTimeDays" | "quantityPerOuter" | "taxRate" | "unitPrice";

export function StockItemEditPage() {
  const { t } = useNeoI18n();
  const { user } = useSession();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const params = useParams();
  const id = params.id ? Number(params.id) : undefined;
  const isNew = id === undefined;

  const lookups = useGetStockItemLookups();
  const item = useGetStockItem(id ?? 0, { query: { enabled: !isNew } });
  const [form, setForm] = useState<SaveStockItemRequest>(empty);
  // 서버가 돌려준 ProblemDetails: 필드 오류는 입력 아래, 나머지(중복 이름, 삭제 불가 등)는 폼 위에.
  const errors = useServerErrors({ fallback: t("app.common.api_error") });

  useEffect(() => {
    if (item.data) setForm(toForm(item.data));
  }, [item.data]);

  const done = async () => {
    await queryClient.invalidateQueries({ predicate: isStockItemsQuery });
    navigate("/stock-items");
  };
  const mutation = { ...errors.handlers, onSuccess: done };
  const create = useCreateStockItem({ mutation });
  const update = useUpdateStockItem({ mutation });
  const remove = useDeleteStockItem({ mutation });
  const saving = create.isPending || update.isPending || remove.isPending;
  const readOnly = !user;

  if (!isNew && item.isPending) return <Loading>{t("app.common.loading")}</Loading>;
  if (!isNew && item.isError) return <Alert message={item.error.message} />;

  // 고친 필드의 서버 오류는 바로 지운다 (Blazor NeoServerValidator 와 같은 동작).
  const setText = (key: TextKey) => (value: string) => {
    errors.clearField(key);
    setForm((f) => ({ ...f, [key]: value }));
  };
  const setNumber = (key: NumberKey) => (value: string) => {
    errors.clearField(key);
    setForm((f) => ({ ...f, [key]: value === "" ? 0 : Number(value) }));
  };

  return (
    <section className="space-y-6">
      <Link to="/stock-items" className="text-sm text-primary hover:underline">
        ← {t("app.common.back")}
      </Link>
      <h1 className="text-2xl font-bold">
        {isNew ? t("app.item.new_title") : t("app.item.edit_title")}
      </h1>
      {readOnly && <p className="text-sm text-muted">{t("app.stock.login_to_edit")}</p>}
      <Alert message={errors.message} />

      <form
        className="space-y-4 rounded-neo border border-line bg-surface p-6"
        onSubmit={(e) => {
          e.preventDefault();
          const data = { ...form, brand: form.brand || null, size: form.size || null };
          if (isNew) create.mutate({ data });
          else update.mutate({ id, data });
        }}
      >
        <fieldset disabled={readOnly || saving} className="space-y-4">
          <Field label={t("app.item.name")} error={errors.field("name")}>
            <TextInput
              value={form.name}
              onChange={(e) => setText("name")(e.target.value)}
              invalid={!!errors.field("name")}
            />
          </Field>
          <div className="grid gap-4 sm:grid-cols-[2fr_1fr]">
            <Field label={t("app.item.supplier")} error={errors.field("supplierId")}>
              <Select
                value={form.supplierId}
                onChange={(e) => {
                  errors.clearField("supplierId");
                  setForm((f) => ({ ...f, supplierId: Number(e.target.value) }));
                }}
                invalid={!!errors.field("supplierId")}
              >
                <option value={0}>{t("app.item.select_supplier")}</option>
                {lookups.data?.suppliers.map((s) => (
                  <option key={s.id} value={s.id}>
                    {s.name}
                  </option>
                ))}
              </Select>
            </Field>
            <Field label={t("app.item.color")} error={errors.field("colorId")}>
              <Select
                value={form.colorId ?? ""}
                onChange={(e) =>
                  setForm((f) => ({ ...f, colorId: Number(e.target.value) || null }))
                }
              >
                <option value="">{t("app.item.no_color")}</option>
                {lookups.data?.colors.map((c) => (
                  <option key={c.id} value={c.id}>
                    {c.name}
                  </option>
                ))}
              </Select>
            </Field>
          </div>
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label={t("app.item.brand")} error={errors.field("brand")}>
              <TextInput
                value={form.brand ?? ""}
                onChange={(e) => setText("brand")(e.target.value)}
              />
            </Field>
            <Field label={t("app.item.size")} error={errors.field("size")}>
              <TextInput
                value={form.size ?? ""}
                onChange={(e) => setText("size")(e.target.value)}
              />
            </Field>
          </div>
          <div className="grid gap-4 sm:grid-cols-3">
            <Field label={t("app.item.unit_price")} error={errors.field("unitPrice")}>
              <TextInput
                type="number"
                step="0.01"
                value={form.unitPrice}
                onChange={(e) => setNumber("unitPrice")(e.target.value)}
                invalid={!!errors.field("unitPrice")}
              />
            </Field>
            <Field
              label={t("app.item.retail_price")}
              error={errors.field("recommendedRetailPrice")}
            >
              <TextInput
                type="number"
                step="0.01"
                value={form.recommendedRetailPrice ?? ""}
                onChange={(e) => {
                  errors.clearField("recommendedRetailPrice");
                  const v = e.target.value;
                  setForm((f) => ({ ...f, recommendedRetailPrice: v === "" ? null : Number(v) }));
                }}
              />
            </Field>
            <Field label={t("app.item.tax_rate")} error={errors.field("taxRate")}>
              <TextInput
                type="number"
                step="0.001"
                value={form.taxRate}
                onChange={(e) => setNumber("taxRate")(e.target.value)}
                invalid={!!errors.field("taxRate")}
              />
            </Field>
            <Field label={t("app.item.lead_time")} error={errors.field("leadTimeDays")}>
              <TextInput
                type="number"
                value={form.leadTimeDays}
                onChange={(e) => setNumber("leadTimeDays")(e.target.value)}
                invalid={!!errors.field("leadTimeDays")}
              />
            </Field>
            <Field
              label={t("app.item.quantity_per_outer")}
              error={errors.field("quantityPerOuter")}
            >
              <TextInput
                type="number"
                value={form.quantityPerOuter}
                onChange={(e) => setNumber("quantityPerOuter")(e.target.value)}
                invalid={!!errors.field("quantityPerOuter")}
              />
            </Field>
          </div>
          <label className="flex items-center gap-2 text-sm">
            <input
              type="checkbox"
              checked={form.isChillerStock}
              onChange={(e) => setForm((f) => ({ ...f, isChillerStock: e.target.checked }))}
            />
            {t("app.item.chiller")}
          </label>
        </fieldset>

        {!readOnly && (
          <div className="flex gap-2">
            <Button type="submit" disabled={saving}>
              {t("app.item.save")}
            </Button>
            {!isNew && item.data && (
              <Button
                variant="danger"
                disabled={saving}
                onClick={() => {
                  if (window.confirm(t("app.item.delete_confirm", item.data.name)))
                    remove.mutate({ id });
                }}
              >
                {t("app.item.delete")}
              </Button>
            )}
          </div>
        )}
      </form>
    </section>
  );
}
