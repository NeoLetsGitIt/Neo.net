import { useNeoI18n, useServerErrors } from "@neo/react";
import { Alert, Field, Loading, TextInput } from "@neo/react/web";
import {
  type SaveItemRequest,
  useCreateItem,
  useDeleteItem,
  useGetItem,
  useUpdateItem,
} from "@neo/starter-api";
import { Button } from "@neo/ui";
import { useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { isItemsQuery, useSession } from "../session";

const empty: SaveItemRequest = { name: "", description: "" };

export function ItemEditPage() {
  const { t } = useNeoI18n();
  const { user } = useSession();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const params = useParams();
  const id = params.id ? Number(params.id) : undefined;
  const isNew = id === undefined;

  const item = useGetItem(id ?? 0, { query: { enabled: !isNew } });
  const [form, setForm] = useState<SaveItemRequest>(empty);
  // 서버가 돌려준 ProblemDetails: 필드 오류는 입력 아래, 나머지(중복 등)는 폼 위에.
  const errors = useServerErrors({ fallback: t("app.common.api_error") });

  useEffect(() => {
    if (item.data) setForm({ name: item.data.name, description: item.data.description });
  }, [item.data]);

  const done = async () => {
    await queryClient.invalidateQueries({ predicate: isItemsQuery });
    navigate("/items");
  };
  const mutation = { ...errors.handlers, onSuccess: done };
  const create = useCreateItem({ mutation });
  const update = useUpdateItem({ mutation });
  const remove = useDeleteItem({ mutation });
  const saving = create.isPending || update.isPending || remove.isPending;
  const readOnly = !user;

  if (!isNew && item.isPending) return <Loading>{t("app.common.loading")}</Loading>;
  if (!isNew && item.isError) return <Alert message={item.error.message} />;

  // 고친 필드의 서버 오류는 바로 지운다.
  const set = (key: keyof SaveItemRequest) => (value: string) => {
    errors.clearField(key);
    setForm((f) => ({ ...f, [key]: value }));
  };

  return (
    <section className="space-y-6">
      <Link to="/items" className="text-sm text-primary hover:underline">
        ← {t("app.common.back")}
      </Link>
      <h1 className="text-2xl font-bold">{isNew ? t("app.item.new_title") : t("app.item.edit_title")}</h1>
      {readOnly && <p className="text-sm text-muted">{t("app.items.login_to_edit")}</p>}
      <Alert message={errors.message} />

      <form
        className="space-y-4 rounded-neo border border-line bg-surface p-6"
        onSubmit={(e) => {
          e.preventDefault();
          if (isNew) create.mutate({ data: form });
          else update.mutate({ id, data: form });
        }}
      >
        <fieldset disabled={readOnly || saving} className="space-y-4">
          <Field label={t("app.item.name")} error={errors.field("name")}>
            <TextInput
              value={form.name}
              onChange={(e) => set("name")(e.target.value)}
              invalid={!!errors.field("name")}
            />
          </Field>
          <Field label={t("app.item.description")} error={errors.field("description")}>
            <TextInput
              value={form.description}
              onChange={(e) => set("description")(e.target.value)}
              invalid={!!errors.field("description")}
            />
          </Field>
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
                  if (window.confirm(t("app.item.delete_confirm", item.data.name))) remove.mutate({ id });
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
