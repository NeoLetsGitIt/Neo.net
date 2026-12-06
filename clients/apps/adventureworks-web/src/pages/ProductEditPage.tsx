import {
  type ProductDto,
  type SaveProductRequest,
  useCreateProduct,
  useDeleteProduct,
  useDiscontinueProduct,
  useGetProduct,
  useGetProductCategories,
  useResumeProduct,
  useUpdateProduct,
} from "@neo/adventureworks-api";
import { useNeoI18n, useServerErrors } from "@neo/react";
import { Alert, Field, Loading, Select, TextInput } from "@neo/react/web";
import { Button } from "@neo/ui";
import { useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { isProductsQuery, useSession } from "../session";

const empty: SaveProductRequest = {
  name: "",
  productNumber: "",
  productSubcategoryId: null,
  color: "",
  size: "",
  standardCost: 0,
  listPrice: 0,
  safetyStockLevel: 100,
  reorderPoint: 75,
};

const toForm = (p: ProductDto): SaveProductRequest => ({
  name: p.name,
  productNumber: p.productNumber,
  productSubcategoryId: p.productSubcategoryId ?? null,
  color: p.color ?? "",
  size: p.size ?? "",
  standardCost: p.standardCost,
  listPrice: p.listPrice,
  safetyStockLevel: p.safetyStockLevel,
  reorderPoint: p.reorderPoint,
});

type TextKey = "name" | "productNumber" | "color" | "size";
type NumberKey = "standardCost" | "listPrice" | "safetyStockLevel" | "reorderPoint";

export function ProductEditPage() {
  const { t, locale } = useNeoI18n();
  const { user } = useSession();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const params = useParams();
  const id = params.id ? Number(params.id) : undefined;
  const isNew = id === undefined;

  const categories = useGetProductCategories();
  const product = useGetProduct(id ?? 0, { query: { enabled: !isNew } });
  const [form, setForm] = useState<SaveProductRequest>(empty);
  // 서버가 돌려준 ProblemDetails: 필드 오류는 입력 아래, 나머지(중복 번호, 삭제 불가 등)는 폼 위에.
  const errors = useServerErrors({ fallback: t("app.common.api_error") });

  useEffect(() => {
    if (product.data) setForm(toForm(product.data));
  }, [product.data]);

  const refresh = () => queryClient.invalidateQueries({ predicate: isProductsQuery });
  const done = async () => {
    await refresh();
    navigate("/products");
  };
  const mutation = { ...errors.handlers, onSuccess: done };
  const create = useCreateProduct({ mutation });
  const update = useUpdateProduct({ mutation });
  const remove = useDeleteProduct({ mutation });
  // 판매 중단/재개는 화면에 머물며 상태만 바꾼다.
  const stay = { ...errors.handlers, onSuccess: () => void refresh() };
  const discontinue = useDiscontinueProduct({ mutation: stay });
  const resume = useResumeProduct({ mutation: stay });
  const saving =
    create.isPending ||
    update.isPending ||
    remove.isPending ||
    discontinue.isPending ||
    resume.isPending;
  const readOnly = !user;

  if (!isNew && product.isPending) return <Loading>{t("app.common.loading")}</Loading>;
  if (!isNew && product.isError) return <Alert message={product.error.message} />;

  // 고친 필드의 서버 오류는 바로 지운다 (Blazor NeoServerValidator 와 같은 동작).
  const setText = (key: TextKey) => (value: string) => {
    errors.clearField(key);
    setForm((f) => ({ ...f, [key]: value }));
  };
  const setNumber = (key: NumberKey) => (value: string) => {
    errors.clearField(key);
    setForm((f) => ({ ...f, [key]: value === "" ? 0 : Number(value) }));
  };
  const current = product.data;

  return (
    <section className="space-y-6">
      <Link to="/products" className="text-sm text-primary hover:underline">
        ← {t("app.common.back")}
      </Link>
      <h1 className="text-2xl font-bold">
        {isNew ? t("app.product.new_title") : t("app.product.edit_title")}
        {current?.sellEndDate && (
          <span className="ml-2 rounded bg-canvas px-2 py-0.5 align-middle text-sm font-normal text-muted">
            {t("app.products.discontinued")}
          </span>
        )}
      </h1>
      {readOnly && <p className="text-sm text-muted">{t("app.products.login_to_edit")}</p>}
      <Alert message={errors.message} />

      <form
        className="space-y-4 rounded-neo border border-line bg-surface p-6"
        onSubmit={(e) => {
          e.preventDefault();
          const data = { ...form, color: form.color || null, size: form.size || null };
          if (isNew) create.mutate({ data });
          else update.mutate({ id, data });
        }}
      >
        <fieldset disabled={readOnly || saving} className="space-y-4">
          <div className="grid gap-4 sm:grid-cols-[2fr_1fr]">
            <Field label={t("app.product.name")} error={errors.field("name")}>
              <TextInput
                value={form.name}
                onChange={(e) => setText("name")(e.target.value)}
                invalid={!!errors.field("name")}
              />
            </Field>
            <Field label={t("app.product.number")} error={errors.field("productNumber")}>
              <TextInput
                value={form.productNumber}
                onChange={(e) => setText("productNumber")(e.target.value)}
                invalid={!!errors.field("productNumber")}
              />
            </Field>
          </div>
          <Field label={t("app.product.category")} error={errors.field("productSubcategoryId")}>
            <Select
              value={form.productSubcategoryId ?? ""}
              onChange={(e) => {
                errors.clearField("productSubcategoryId");
                setForm((f) => ({ ...f, productSubcategoryId: Number(e.target.value) || null }));
              }}
            >
              <option value="">{t("app.product.no_category")}</option>
              {categories.data?.map((c) => (
                <optgroup key={c.id} label={c.name}>
                  {c.subcategories.map((s) => (
                    <option key={s.id} value={s.id}>
                      {s.name}
                    </option>
                  ))}
                </optgroup>
              ))}
            </Select>
          </Field>
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label={t("app.product.color")} error={errors.field("color")}>
              <TextInput
                value={form.color ?? ""}
                onChange={(e) => setText("color")(e.target.value)}
              />
            </Field>
            <Field label={t("app.product.size")} error={errors.field("size")}>
              <TextInput
                value={form.size ?? ""}
                onChange={(e) => setText("size")(e.target.value)}
              />
            </Field>
            <Field label={t("app.product.standard_cost")} error={errors.field("standardCost")}>
              <TextInput
                type="number"
                step="0.01"
                value={form.standardCost}
                onChange={(e) => setNumber("standardCost")(e.target.value)}
                invalid={!!errors.field("standardCost")}
              />
            </Field>
            <Field label={t("app.product.list_price")} error={errors.field("listPrice")}>
              <TextInput
                type="number"
                step="0.01"
                value={form.listPrice}
                onChange={(e) => setNumber("listPrice")(e.target.value)}
                invalid={!!errors.field("listPrice")}
              />
            </Field>
            <Field label={t("app.product.safety_stock")} error={errors.field("safetyStockLevel")}>
              <TextInput
                type="number"
                value={form.safetyStockLevel}
                onChange={(e) => setNumber("safetyStockLevel")(e.target.value)}
                invalid={!!errors.field("safetyStockLevel")}
              />
            </Field>
            <Field label={t("app.product.reorder_point")} error={errors.field("reorderPoint")}>
              <TextInput
                type="number"
                value={form.reorderPoint}
                onChange={(e) => setNumber("reorderPoint")(e.target.value)}
                invalid={!!errors.field("reorderPoint")}
              />
            </Field>
          </div>
        </fieldset>

        {!readOnly && (
          <div className="flex flex-wrap gap-2">
            <Button type="submit" disabled={saving}>
              {t("app.product.save")}
            </Button>
            <span className="flex-1" />
            {current && id !== undefined && (
              <>
                {current.sellEndDate ? (
                  <Button variant="ghost" disabled={saving} onClick={() => resume.mutate({ id })}>
                    {t("app.product.resume")}
                  </Button>
                ) : (
                  <Button
                    variant="ghost"
                    disabled={saving}
                    onClick={() => discontinue.mutate({ id })}
                  >
                    {t("app.product.discontinue")}
                  </Button>
                )}
                <Button
                  variant="danger"
                  disabled={saving}
                  onClick={() => {
                    if (window.confirm(t("app.product.delete_confirm", current.name)))
                      remove.mutate({ id });
                  }}
                >
                  {t("app.product.delete")}
                </Button>
              </>
            )}
          </div>
        )}
      </form>

      {current && (
        <p className="text-xs text-muted">
          {t(
            "app.product.selling_since",
            new Date(current.sellStartDate).toLocaleDateString(locale),
          )}
          {" · "}
          {t("app.product.modified", new Date(current.modifiedDate).toLocaleString(locale))}
        </p>
      )}
    </section>
  );
}
