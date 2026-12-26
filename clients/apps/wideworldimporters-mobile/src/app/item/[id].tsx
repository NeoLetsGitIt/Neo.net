import { useServerErrors } from "@neo/react";
import { Button, colors, ErrorText, Field } from "@neo/react-native";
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
import { Stack, useLocalSearchParams, useRouter } from "expo-router";
import { useEffect, useState } from "react";
import {
  ActivityIndicator,
  Alert,
  Pressable,
  ScrollView,
  StyleSheet,
  Switch,
  Text,
  View,
} from "react-native";
import { useI18n } from "@/lib/i18n";

/** 숫자 입력은 글자로 들고 있다가 저장할 때 바꾼다 (입력 중인 "12." 같은 값을 지우지 않도록). */
interface Form {
  name: string;
  supplierId: number;
  colorId: number | null;
  brand: string;
  size: string;
  unitPrice: string;
  recommendedRetailPrice: string;
  taxRate: string;
  leadTimeDays: string;
  quantityPerOuter: string;
  isChillerStock: boolean;
}

const empty: Form = {
  name: "",
  supplierId: 0,
  colorId: null,
  brand: "",
  size: "",
  unitPrice: "0",
  recommendedRetailPrice: "",
  taxRate: "15",
  leadTimeDays: "7",
  quantityPerOuter: "1",
  isChillerStock: false,
};

const toForm = (s: StockItemDto): Form => ({
  name: s.name,
  supplierId: s.supplierId,
  colorId: s.colorId ?? null,
  brand: s.brand ?? "",
  size: s.size ?? "",
  unitPrice: String(s.unitPrice),
  recommendedRetailPrice: s.recommendedRetailPrice == null ? "" : String(s.recommendedRetailPrice),
  taxRate: String(s.taxRate),
  leadTimeDays: String(s.leadTimeDays),
  quantityPerOuter: String(s.quantityPerOuter),
  isChillerStock: s.isChillerStock,
});

const toRequest = (f: Form): SaveStockItemRequest => ({
  name: f.name,
  supplierId: f.supplierId,
  colorId: f.colorId,
  brand: f.brand || null,
  size: f.size || null,
  unitPrice: Number(f.unitPrice) || 0,
  recommendedRetailPrice: f.recommendedRetailPrice === "" ? null : Number(f.recommendedRetailPrice),
  taxRate: Number(f.taxRate) || 0,
  leadTimeDays: Number(f.leadTimeDays) || 0,
  quantityPerOuter: Number(f.quantityPerOuter) || 0,
  isChillerStock: f.isChillerStock,
});

/** 품목 등록(/item/new)·수정(/item/1). 서버 검증 오류는 입력 아래에 보여 준다 — 웹 화면과 같은 규칙. */
export default function StockItemScreen() {
  const { t } = useI18n();
  const router = useRouter();
  const queryClient = useQueryClient();
  const params = useLocalSearchParams<{ id: string }>();
  const isNew = params.id === "new";
  const id = isNew ? 0 : Number(params.id);

  const lookups = useGetStockItemLookups();
  const item = useGetStockItem(id, { query: { enabled: !isNew } });
  const [form, setForm] = useState<Form>(empty);
  const errors = useServerErrors({ fallback: t("app.common.api_error") });

  useEffect(() => {
    if (item.data) setForm(toForm(item.data));
  }, [item.data]);

  const done = async () => {
    await queryClient.invalidateQueries();
    router.back();
  };
  const mutation = { ...errors.handlers, onSuccess: done };
  const create = useCreateStockItem({ mutation });
  const update = useUpdateStockItem({ mutation });
  const remove = useDeleteStockItem({ mutation });
  const saving = create.isPending || update.isPending || remove.isPending;

  if (!isNew && item.isPending) return <ActivityIndicator style={styles.status} />;

  const set =
    (key: Exclude<keyof Form, "supplierId" | "colorId" | "isChillerStock">) => (value: string) => {
      errors.clearField(key);
      setForm((f) => ({ ...f, [key]: value }));
    };
  const save = () => {
    if (isNew) create.mutate({ data: toRequest(form) });
    else update.mutate({ id, data: toRequest(form) });
  };
  const confirmDelete = () =>
    Alert.alert(t("neo.dialog.notice"), t("app.item.delete_confirm", form.name), [
      { text: t("neo.dialog.cancel"), style: "cancel" },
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
        onChangeText={set("name")}
        error={errors.field("name")}
      />

      <Text style={styles.label}>{t("app.item.supplier")}</Text>
      <View style={styles.chips}>
        {lookups.data?.suppliers.map((s) => (
          <Chip
            key={s.id}
            label={s.name}
            on={form.supplierId === s.id}
            onPress={() => {
              errors.clearField("supplierId");
              setForm((f) => ({ ...f, supplierId: s.id }));
            }}
          />
        ))}
      </View>
      <ErrorText>{errors.field("supplierId")}</ErrorText>

      <Text style={styles.label}>{t("app.item.color")}</Text>
      <ScrollView horizontal showsHorizontalScrollIndicator={false}>
        <Chip
          label={t("app.item.no_color")}
          on={form.colorId === null}
          onPress={() => setForm((f) => ({ ...f, colorId: null }))}
        />
        {lookups.data?.colors.map((c) => (
          <Chip
            key={c.id}
            label={c.name}
            on={form.colorId === c.id}
            onPress={() => setForm((f) => ({ ...f, colorId: c.id }))}
          />
        ))}
      </ScrollView>

      <View style={styles.pair}>
        <View style={styles.half}>
          <Field
            label={t("app.item.brand")}
            value={form.brand}
            onChangeText={set("brand")}
            error={errors.field("brand")}
          />
        </View>
        <View style={styles.half}>
          <Field
            label={t("app.item.size")}
            value={form.size}
            onChangeText={set("size")}
            error={errors.field("size")}
          />
        </View>
      </View>
      <View style={styles.pair}>
        <View style={styles.half}>
          <Field
            label={t("app.item.unit_price")}
            value={form.unitPrice}
            onChangeText={set("unitPrice")}
            keyboardType="decimal-pad"
            error={errors.field("unitPrice")}
          />
        </View>
        <View style={styles.half}>
          <Field
            label={t("app.item.retail_price")}
            value={form.recommendedRetailPrice}
            onChangeText={set("recommendedRetailPrice")}
            keyboardType="decimal-pad"
            error={errors.field("recommendedRetailPrice")}
          />
        </View>
      </View>
      <View style={styles.pair}>
        <View style={styles.half}>
          <Field
            label={t("app.item.tax_rate")}
            value={form.taxRate}
            onChangeText={set("taxRate")}
            keyboardType="decimal-pad"
            error={errors.field("taxRate")}
          />
        </View>
        <View style={styles.half}>
          <Field
            label={t("app.item.lead_time")}
            value={form.leadTimeDays}
            onChangeText={set("leadTimeDays")}
            keyboardType="number-pad"
            error={errors.field("leadTimeDays")}
          />
        </View>
      </View>
      <Field
        label={t("app.item.quantity_per_outer")}
        value={form.quantityPerOuter}
        onChangeText={set("quantityPerOuter")}
        keyboardType="number-pad"
        error={errors.field("quantityPerOuter")}
      />
      <View style={styles.switchRow}>
        <Text style={styles.label}>{t("app.item.chiller")}</Text>
        <Switch
          value={form.isChillerStock}
          onValueChange={(isChillerStock) => setForm((f) => ({ ...f, isChillerStock }))}
        />
      </View>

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

function Chip({ label, on, onPress }: { label: string; on: boolean; onPress: () => void }) {
  return (
    <Pressable
      accessibilityRole="radio"
      accessibilityState={{ selected: on }}
      onPress={onPress}
      style={[styles.chip, on && styles.chipOn]}
    >
      <Text style={on ? styles.chipTextOn : styles.chipText}>{label}</Text>
    </Pressable>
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
    paddingHorizontal: 12,
    paddingVertical: 6,
    marginRight: 8,
    backgroundColor: colors.surface,
  },
  chipOn: { backgroundColor: colors.primary, borderColor: colors.primary },
  chipText: { color: colors.text, fontSize: 13 },
  chipTextOn: { color: colors.onPrimary, fontWeight: "600", fontSize: 13 },
  pair: { flexDirection: "row", gap: 12 },
  half: { flex: 1 },
  switchRow: { flexDirection: "row", alignItems: "center", justifyContent: "space-between" },
});
