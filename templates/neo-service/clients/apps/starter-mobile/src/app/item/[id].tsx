import { useServerErrors } from "@neo/react";
import { Button, colors, ErrorText, Field } from "@neo/react-native";
import {
  type SaveItemRequest,
  useCreateItem,
  useDeleteItem,
  useGetItem,
  useUpdateItem,
} from "@neo/starter-api";
import { useQueryClient } from "@tanstack/react-query";
import { Stack, useLocalSearchParams, useRouter } from "expo-router";
import { useEffect, useState } from "react";
import { ActivityIndicator, Alert, ScrollView, StyleSheet } from "react-native";
import { useI18n } from "@/lib/i18n";

const empty: SaveItemRequest = { name: "", description: "" };

/** 추가(/item/new)·수정(/item/3). 서버 검증 오류는 입력 아래에 보여 준다 — 웹 화면과 같은 규칙. */
export default function ItemScreen() {
  const { t } = useI18n();
  const router = useRouter();
  const queryClient = useQueryClient();
  const params = useLocalSearchParams<{ id: string }>();
  const isNew = params.id === "new";
  const id = isNew ? 0 : Number(params.id);

  const item = useGetItem(id, { query: { enabled: !isNew } });
  const [form, setForm] = useState<SaveItemRequest>(empty);
  const errors = useServerErrors({ fallback: t("app.common.api_error") });

  useEffect(() => {
    if (item.data) setForm({ name: item.data.name, description: item.data.description });
  }, [item.data]);

  const done = async () => {
    await queryClient.invalidateQueries();
    router.back();
  };
  const mutation = { ...errors.handlers, onSuccess: done };
  const create = useCreateItem({ mutation });
  const update = useUpdateItem({ mutation });
  const remove = useDeleteItem({ mutation });
  const saving = create.isPending || update.isPending || remove.isPending;

  if (!isNew && item.isPending) return <ActivityIndicator style={styles.status} />;

  const save = () => {
    if (isNew) create.mutate({ data: form });
    else update.mutate({ id, data: form });
  };
  const confirmDelete = () =>
    Alert.alert(t("app.dialog.notice"), t("app.item.delete_confirm", form.name), [
      { text: t("app.dialog.cancel"), style: "cancel" },
      { text: t("app.item.delete"), style: "destructive", onPress: () => remove.mutate({ id }) },
    ]);

  return (
    <ScrollView contentContainerStyle={styles.container} keyboardShouldPersistTaps="handled">
      <Stack.Screen
        options={{ headerTitle: isNew ? t("app.item.new_title") : t("app.item.edit_title") }}
      />
      <ErrorText>{errors.message}</ErrorText>
      <Field
        label={t("app.item.name")}
        value={form.name}
        onChangeText={(name) => {
          errors.clearField("name");
          setForm((f) => ({ ...f, name }));
        }}
        error={errors.field("name")}
      />
      <Field
        label={t("app.item.description")}
        value={form.description}
        onChangeText={(description) => setForm((f) => ({ ...f, description }))}
        error={errors.field("description")}
        multiline
      />
      <Button title={t("app.item.save")} onPress={save} disabled={saving} />
      {!isNew && (
        <Button
          title={t("app.item.delete")}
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
});
