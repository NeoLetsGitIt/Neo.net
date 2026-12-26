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

/** 숫자 입력은 글자로 들고 있다가 저장할 때 바꾼다 (입력 중인 "12." 같은 값을 지우지 않도록). */
interface Form {
  name: string;
  productNumber: string;
  productSubcategoryId: number | null;
  color: string;
  size: string;
  standardCost: string;
  listPrice: string;
  safetyStockLevel: string;
  reorderPoint: string;
}

const empty: Form = {
  name: "",
  productNumber: "",
  productSubcategoryId: null,
  color: "",
  size: "",
  standardCost: "0",
  listPrice: "0",
  safetyStockLevel: "100",
  reorderPoint: "75",
};

const toForm = (p: ProductDto): Form => ({
  name: p.name,
  productNumber: p.productNumber,
  productSubcategoryId: p.productSubcategoryId ?? null,
  color: p.color ?? "",
  size: p.size ?? "",
  standardCost: String(p.standardCost),
  listPrice: String(p.listPrice),
  safetyStockLevel: String(p.safetyStockLevel),
  reorderPoint: String(p.reorderPoint),
});

const toRequest = (f: Form): SaveProductRequest => ({
  name: f.name,
  productNumber: f.productNumber,
  productSubcategoryId: f.productSubcategoryId,
  color: f.color || null,
  size: f.size || null,
  standardCost: Number(f.standardCost) || 0,
  listPrice: Number(f.listPrice) || 0,
  safetyStockLevel: Number(f.safetyStockLevel) || 0,
  reorderPoint: Number(f.reorderPoint) || 0,
});

/** 제품 등록(/product/new)·수정(/product/680). 서버 검증 오류는 입력 아래에 보여 준다 — 웹 화면과 같은 규칙. */
export default function ProductScreen() {
  const { t, locale } = useI18n();
  const router = useRouter();
  const queryClient = useQueryClient();
  const params = useLocalSearchParams<{ id: string }>();
  const isNew = params.id === "new";
  const id = isNew ? 0 : Number(params.id);

  const categories = useGetProductCategories();
  const product = useGetProduct(id, { query: { enabled: !isNew } });
  const [form, setForm] = useState<Form>(empty);
  const [categoryId, setCategoryId] = useState<number | undefined>();
  const errors = useServerErrors({ fallback: t("app.common.api_error") });

  useEffect(() => {
    if (!product.data) return;
    setForm(toForm(product.data));
    const owner = categories.data?.find((c) =>
      c.subcategories.some((s) => s.id === product.data.productSubcategoryId),
    );
    setCategoryId(owner?.id);
  }, [product.data, categories.data]);

  const done = async () => {
    await queryClient.invalidateQueries();
    router.back();
  };
  const mutation = { ...errors.handlers, onSuccess: done };
  const create = useCreateProduct({ mutation });
  const update = useUpdateProduct({ mutation });
  const remove = useDeleteProduct({ mutation });
  const stay = { ...errors.handlers, onSuccess: () => void queryClient.invalidateQueries() };
  const discontinue = useDiscontinueProduct({ mutation: stay });
  const resume = useResumeProduct({ mutation: stay });
  const saving =
    create.isPending ||
    update.isPending ||
    remove.isPending ||
    discontinue.isPending ||
    resume.isPending;

  if (!isNew && product.isPending) return <ActivityIndicator style={styles.status} />;

  const set = (key: keyof Form) => (value: string) => {
    errors.clearField(key);
    setForm((f) => ({ ...f, [key]: value }));
  };
  const save = () => {
    if (isNew) create.mutate({ data: toRequest(form) });
    else update.mutate({ id, data: toRequest(form) });
  };
  const confirmDelete = () =>
    Alert.alert(t("neo.dialog.notice"), t("app.product.delete_confirm", form.name), [
      { text: t("neo.dialog.cancel"), style: "cancel" },
      { text: t("app.product.delete"), style: "destructive", onPress: () => remove.mutate({ id }) },
    ]);
  const subcategories = categories.data?.find((c) => c.id === categoryId)?.subcategories ?? [];
  const current = product.data;

  return (
    <ScrollView contentContainerStyle={styles.container} keyboardShouldPersistTaps="handled">
      <Stack.Screen
        options={{ headerTitle: isNew ? t("app.product.new_title") : t("app.product.edit_title") }}
      />
      {current?.sellEndDate && <Text style={styles.badge}>{t("app.products.discontinued")}</Text>}
      <ErrorText>{errors.message}</ErrorText>
      <Field
        label={t("app.product.name")}
        value={form.name}
        onChangeText={set("name")}
        error={errors.field("name")}
      />
      <Field
        label={t("app.product.number")}
        value={form.productNumber}
        onChangeText={set("productNumber")}
        autoCapitalize="characters"
        error={errors.field("productNumber")}
      />

      {/* 카테고리 → 하위 카테고리 두 단계로 고른다 (모바일에서 긴 목록 대신) */}
      <Text style={styles.label}>{t("app.product.category")}</Text>
      <View style={styles.chips}>
        <Chip
          label={t("app.product.no_category")}
          on={categoryId === undefined}
          onPress={() => {
            setCategoryId(undefined);
            setForm((f) => ({ ...f, productSubcategoryId: null }));
          }}
        />
        {categories.data?.map((c) => (
          <Chip
            key={c.id}
            label={c.name}
            on={categoryId === c.id}
            onPress={() => setCategoryId(c.id)}
          />
        ))}
      </View>
      {subcategories.length > 0 && (
        <View style={styles.chips}>
          {subcategories.map((s) => (
            <Chip
              key={s.id}
              label={s.name}
              on={form.productSubcategoryId === s.id}
              onPress={() => {
                errors.clearField("productSubcategoryId");
                setForm((f) => ({ ...f, productSubcategoryId: s.id }));
              }}
            />
          ))}
        </View>
      )}
      <ErrorText>{errors.field("productSubcategoryId")}</ErrorText>

      <View style={styles.pair}>
        <View style={styles.half}>
          <Field
            label={t("app.product.color")}
            value={form.color}
            onChangeText={set("color")}
            error={errors.field("color")}
          />
        </View>
        <View style={styles.half}>
          <Field
            label={t("app.product.size")}
            value={form.size}
            onChangeText={set("size")}
            error={errors.field("size")}
          />
        </View>
      </View>
      <View style={styles.pair}>
        <View style={styles.half}>
          <Field
            label={t("app.product.standard_cost")}
            value={form.standardCost}
            onChangeText={set("standardCost")}
            keyboardType="decimal-pad"
            error={errors.field("standardCost")}
          />
        </View>
        <View style={styles.half}>
          <Field
            label={t("app.product.list_price")}
            value={form.listPrice}
            onChangeText={set("listPrice")}
            keyboardType="decimal-pad"
            error={errors.field("listPrice")}
          />
        </View>
      </View>
      <View style={styles.pair}>
        <View style={styles.half}>
          <Field
            label={t("app.product.safety_stock")}
            value={form.safetyStockLevel}
            onChangeText={set("safetyStockLevel")}
            keyboardType="number-pad"
            error={errors.field("safetyStockLevel")}
          />
        </View>
        <View style={styles.half}>
          <Field
            label={t("app.product.reorder_point")}
            value={form.reorderPoint}
            onChangeText={set("reorderPoint")}
            keyboardType="number-pad"
            error={errors.field("reorderPoint")}
          />
        </View>
      </View>

      <Button title={t("app.product.save")} onPress={save} disabled={saving} />
      {current && (
        <>
          <Button
            title={current.sellEndDate ? t("app.product.resume") : t("app.product.discontinue")}
            variant="secondary"
            disabled={saving}
            onPress={() => (current.sellEndDate ? resume : discontinue).mutate({ id })}
          />
          <Button
            title={t("app.product.delete")}
            variant="danger"
            onPress={confirmDelete}
            disabled={saving}
          />
          <Text style={styles.footnote}>
            {t(
              "app.product.selling_since",
              new Date(current.sellStartDate).toLocaleDateString(locale),
            )}
            {"\n"}
            {t("app.product.modified", new Date(current.modifiedDate).toLocaleString(locale))}
          </Text>
        </>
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
  badge: { alignSelf: "flex-start", color: colors.muted, fontWeight: "600" },
  label: { fontSize: 14, fontWeight: "600", color: colors.text },
  chips: { flexDirection: "row", flexWrap: "wrap", gap: 8 },
  chip: {
    borderWidth: 1,
    borderColor: colors.border,
    borderRadius: 999,
    paddingHorizontal: 12,
    paddingVertical: 6,
    backgroundColor: colors.surface,
  },
  chipOn: { backgroundColor: colors.primary, borderColor: colors.primary },
  chipText: { color: colors.text, fontSize: 13 },
  chipTextOn: { color: colors.onPrimary, fontWeight: "600", fontSize: 13 },
  pair: { flexDirection: "row", gap: 12 },
  half: { flex: 1 },
  footnote: { fontSize: 12, color: colors.muted, lineHeight: 18 },
});
