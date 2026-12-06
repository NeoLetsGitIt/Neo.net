import {
  type SaveHeroRequest,
  useCreateHero,
  useDeleteHero,
  useGetComics,
  useGetHero,
  useUpdateHero,
} from "@neo/heroes-api";
import { useNeoI18n, useServerErrors } from "@neo/react";
import { Alert, Field, Loading, Select, TextInput } from "@neo/react/web";
import { Button } from "@neo/ui";
import { useQueryClient } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import { isHeroesQuery, useSession } from "../session";

const empty: SaveHeroRequest = { heroName: "", firstName: "", lastName: "", comicId: 0 };

export function HeroEditPage() {
  const { t, locale } = useNeoI18n();
  const { user } = useSession();
  const navigate = useNavigate();
  const queryClient = useQueryClient();
  const params = useParams();
  const id = params.id ? Number(params.id) : undefined;
  const isNew = id === undefined;

  const comics = useGetComics();
  const hero = useGetHero(id ?? 0, { query: { enabled: !isNew } });
  const [form, setForm] = useState<SaveHeroRequest>(empty);
  // 서버가 돌려준 ProblemDetails: 필드 오류는 입력 아래, 나머지(중복 이름 등)는 폼 위에.
  const errors = useServerErrors({ fallback: t("app.common.api_error") });

  useEffect(() => {
    if (hero.data) {
      const { heroName, firstName, lastName, comicId } = hero.data;
      setForm({ heroName, firstName, lastName, comicId });
    }
  }, [hero.data]);

  const done = async () => {
    await queryClient.invalidateQueries({ predicate: isHeroesQuery });
    navigate("/heroes");
  };
  const mutation = { ...errors.handlers, onSuccess: done };
  const create = useCreateHero({ mutation });
  const update = useUpdateHero({ mutation });
  const remove = useDeleteHero({ mutation });
  const saving = create.isPending || update.isPending || remove.isPending;
  const readOnly = !user;

  if (!isNew && hero.isPending) return <Loading>{t("app.common.loading")}</Loading>;
  if (!isNew && hero.isError) return <Alert message={hero.error.message} />;

  // 고친 필드의 서버 오류는 바로 지운다 (Blazor NeoServerValidator 와 같은 동작).
  const set = (key: keyof SaveHeroRequest) => (value: string) => {
    errors.clearField(key);
    setForm((f) => ({ ...f, [key]: key === "comicId" ? Number(value) : value }));
  };

  return (
    <section className="space-y-6">
      <Link to="/heroes" className="text-sm text-primary hover:underline">
        ← {t("app.common.back")}
      </Link>
      <h1 className="text-2xl font-bold">
        {isNew ? t("app.hero.new_title") : t("app.hero.edit_title")}
      </h1>
      {readOnly && <p className="text-sm text-muted">{t("app.heroes.login_to_edit")}</p>}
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
          <Field label={t("app.hero.name")} error={errors.field("heroName")}>
            <TextInput
              value={form.heroName}
              onChange={(e) => set("heroName")(e.target.value)}
              invalid={!!errors.field("heroName")}
            />
          </Field>
          <div className="grid gap-4 sm:grid-cols-2">
            <Field label={t("app.hero.first_name")} error={errors.field("firstName")}>
              <TextInput
                value={form.firstName}
                onChange={(e) => set("firstName")(e.target.value)}
              />
            </Field>
            <Field label={t("app.hero.last_name")} error={errors.field("lastName")}>
              <TextInput value={form.lastName} onChange={(e) => set("lastName")(e.target.value)} />
            </Field>
          </div>
          <Field label={t("app.hero.publisher")} error={errors.field("comicId")}>
            <Select
              value={form.comicId}
              onChange={(e) => set("comicId")(e.target.value)}
              invalid={!!errors.field("comicId")}
            >
              <option value={0}>{t("app.hero.select_publisher")}</option>
              {comics.data?.map((c) => (
                <option key={c.id} value={c.id}>
                  {c.name}
                </option>
              ))}
            </Select>
          </Field>
        </fieldset>

        {!readOnly && (
          <div className="flex gap-2">
            <Button type="submit" disabled={saving}>
              {t("app.hero.save")}
            </Button>
            {!isNew && hero.data && (
              <Button
                variant="danger"
                disabled={saving}
                onClick={() => {
                  if (window.confirm(t("app.hero.delete_confirm", hero.data.heroName)))
                    remove.mutate({ id });
                }}
              >
                {t("app.hero.delete")}
              </Button>
            )}
          </div>
        )}
      </form>

      {hero.data && (
        <p className="text-xs text-muted">
          {t(
            "app.hero.created",
            hero.data.createdBy ?? "-",
            new Date(hero.data.createdAtUtc).toLocaleString(locale),
          )}
        </p>
      )}
    </section>
  );
}
