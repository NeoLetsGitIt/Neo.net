import {
  type SaveHeroRequest,
  useCreateHero,
  useDeleteHero,
  useGetComics,
  useGetHero,
  useUpdateHero,
} from "@neo/heroes-api";
import { useServerErrors } from "@neo/react";
import { Button, colors, ErrorText, Field } from "@neo/react-native";
import { useQueryClient } from "@tanstack/react-query";
import { Stack, useLocalSearchParams, useRouter } from "expo-router";
import { useEffect, useState } from "react";
import {
  ActivityIndicator,
  Alert,
  Pressable,
  ScrollView,
  StyleSheet,
  Text,
  View,
} from "react-native";
import { useI18n } from "@/lib/i18n";

const empty: SaveHeroRequest = { heroName: "", firstName: "", lastName: "", comicId: 0 };

/** 히어로 등록(/hero/new)·수정(/hero/3). 서버 검증 오류는 입력 아래에 보여 준다 — 웹 화면과 같은 규칙. */
export default function HeroScreen() {
  const { t } = useI18n();
  const router = useRouter();
  const queryClient = useQueryClient();
  const params = useLocalSearchParams<{ id: string }>();
  const isNew = params.id === "new";
  const id = isNew ? 0 : Number(params.id);

  const comics = useGetComics();
  const hero = useGetHero(id, { query: { enabled: !isNew } });
  const [form, setForm] = useState<SaveHeroRequest>(empty);
  const errors = useServerErrors({ fallback: t("app.common.api_error") });

  useEffect(() => {
    if (hero.data) {
      const { heroName, firstName, lastName, comicId } = hero.data;
      setForm({ heroName, firstName, lastName, comicId });
    }
  }, [hero.data]);

  const done = async () => {
    await queryClient.invalidateQueries();
    router.back();
  };
  const mutation = { ...errors.handlers, onSuccess: done };
  const create = useCreateHero({ mutation });
  const update = useUpdateHero({ mutation });
  const remove = useDeleteHero({ mutation });
  const saving = create.isPending || update.isPending || remove.isPending;

  if (!isNew && hero.isPending) return <ActivityIndicator style={styles.status} />;

  const save = () => {
    if (isNew) create.mutate({ data: form });
    else update.mutate({ id, data: form });
  };
  const confirmDelete = () =>
    Alert.alert(t("neo.dialog.notice"), t("app.hero.delete_confirm", form.heroName), [
      { text: t("neo.dialog.cancel"), style: "cancel" },
      { text: t("app.hero.delete"), style: "destructive", onPress: () => remove.mutate({ id }) },
    ]);

  return (
    <ScrollView contentContainerStyle={styles.container} keyboardShouldPersistTaps="handled">
      <Stack.Screen
        options={{ headerTitle: isNew ? t("app.hero.new_title") : t("app.hero.edit_title") }}
      />
      <ErrorText>{errors.message}</ErrorText>
      <Field
        label={t("app.hero.name")}
        value={form.heroName}
        onChangeText={(heroName) => {
          errors.clearField("heroName");
          setForm((f) => ({ ...f, heroName }));
        }}
        error={errors.field("heroName")}
      />
      <Field
        label={t("app.hero.first_name")}
        value={form.firstName}
        onChangeText={(firstName) => setForm((f) => ({ ...f, firstName }))}
        error={errors.field("firstName")}
      />
      <Field
        label={t("app.hero.last_name")}
        value={form.lastName}
        onChangeText={(lastName) => setForm((f) => ({ ...f, lastName }))}
        error={errors.field("lastName")}
      />

      <Text style={styles.label}>{t("app.hero.publisher")}</Text>
      <View style={styles.chips}>
        {comics.data?.map((c) => (
          <Pressable
            key={c.id}
            accessibilityRole="radio"
            accessibilityState={{ selected: form.comicId === c.id }}
            onPress={() => setForm((f) => ({ ...f, comicId: c.id }))}
            style={[styles.chip, form.comicId === c.id && styles.chipOn]}
          >
            <Text style={form.comicId === c.id ? styles.chipTextOn : styles.chipText}>
              {c.name}
            </Text>
          </Pressable>
        ))}
      </View>
      <ErrorText>{errors.field("comicId")}</ErrorText>

      <Button title={t("app.hero.save")} onPress={save} disabled={saving} />
      {!isNew && (
        <Button
          title={t("app.hero.delete")}
          variant="danger"
          onPress={confirmDelete}
          disabled={saving}
        />
      )}
    </ScrollView>
  );
}

const styles = StyleSheet.create({
  container: { padding: 16, gap: 14, backgroundColor: colors.background, flexGrow: 1 },
  status: { marginTop: 32 },
  label: { fontSize: 14, fontWeight: "600", color: colors.text },
  chips: { flexDirection: "row", flexWrap: "wrap", gap: 8 },
  chip: {
    borderWidth: 1,
    borderColor: colors.border,
    borderRadius: 999,
    paddingHorizontal: 14,
    paddingVertical: 8,
    backgroundColor: colors.surface,
  },
  chipOn: { backgroundColor: colors.primary, borderColor: colors.primary },
  chipText: { color: colors.text },
  chipTextOn: { color: colors.onPrimary, fontWeight: "600" },
});
