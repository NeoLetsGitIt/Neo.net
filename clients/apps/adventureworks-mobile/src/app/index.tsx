import { type ProductDto, useGetProductCategories, useGetProducts } from "@neo/adventureworks-api";
import { colors, ErrorText, useNeoSession } from "@neo/react-native";
import { Link, Stack, useRouter } from "expo-router";
import { useState } from "react";
import {
  ActivityIndicator,
  FlatList,
  Pressable,
  ScrollView,
  StyleSheet,
  Text,
  TextInput,
  View,
} from "react-native";
import { LoginForm } from "@/components/login-form";
import { useI18n } from "@/lib/i18n";
import { formatUsd } from "@/lib/money";

const PAGE_SIZE = 30;

// 로그인했으면 제품 목록, 아니면 로그인 화면 — MAUI 앱과 같은 구성.
export default function HomeScreen() {
  const { t } = useI18n();
  const { session, ready } = useNeoSession();

  if (!ready) {
    return (
      <View style={styles.center}>
        <ActivityIndicator />
      </View>
    );
  }
  if (!session) {
    return (
      <>
        <Stack.Screen options={{ headerTitle: t("neo.login.title"), headerRight: () => null }} />
        <LoginForm />
      </>
    );
  }
  return <ProductList />;
}

function ProductList() {
  const { t } = useI18n();
  const { session, signOut } = useNeoSession();
  const router = useRouter();
  const [search, setSearch] = useState("");
  const [q, setQ] = useState("");
  const [categoryId, setCategoryId] = useState<number | undefined>();
  const [page, setPage] = useState(1);
  const categories = useGetProductCategories();
  const products = useGetProducts({ q: q || undefined, categoryId, page, size: PAGE_SIZE });
  const totalPages = products.data?.totalPages ?? 0;

  const pickCategory = (id: number | undefined) => {
    setCategoryId(id);
    setPage(1);
  };

  return (
    <View style={styles.container}>
      <Stack.Screen
        options={{
          headerTitle: t("app.products.title"),
          headerRight: () => (
            <Pressable onPress={() => void signOut()} hitSlop={8} accessibilityRole="button">
              <Text style={styles.link}>{t("app.products.logout")}</Text>
            </Pressable>
          ),
        }}
      />
      <Text style={styles.user}>{session?.name}</Text>
      <View style={styles.searchRow}>
        <TextInput
          value={search}
          onChangeText={setSearch}
          onSubmitEditing={() => {
            setQ(search.trim());
            setPage(1);
          }}
          placeholder={t("app.products.search")}
          returnKeyType="search"
          style={styles.search}
        />
        <Link href="/product/new" asChild>
          <Pressable style={styles.add} accessibilityRole="button">
            <Text style={styles.addText}>{t("app.products.add")}</Text>
          </Pressable>
        </Link>
      </View>

      <ScrollView horizontal showsHorizontalScrollIndicator={false} style={styles.chipBar}>
        <Chip
          label={t("app.products.all_categories")}
          on={categoryId === undefined}
          onPress={() => pickCategory(undefined)}
        />
        {categories.data?.map((c) => (
          <Chip
            key={c.id}
            label={c.name}
            on={categoryId === c.id}
            onPress={() => pickCategory(c.id)}
          />
        ))}
      </ScrollView>

      {products.isPending && <ActivityIndicator style={styles.status} />}
      {products.isError && <ErrorText>{t("app.common.api_error")}</ErrorText>}

      <FlatList<ProductDto>
        data={products.data?.items ?? []}
        keyExtractor={(item) => String(item.id)}
        refreshing={products.isRefetching}
        onRefresh={() => void products.refetch()}
        ListEmptyComponent={
          products.isSuccess ? (
            <Text style={styles.empty}>{t("app.products.empty")}</Text>
          ) : undefined
        }
        renderItem={({ item }) => (
          <Pressable
            style={styles.row}
            onPress={() =>
              router.push({ pathname: "/product/[id]", params: { id: String(item.id) } })
            }
          >
            <View style={styles.rowMain}>
              <Text style={[styles.name, item.sellEndDate ? styles.ended : undefined]}>
                {item.name}
              </Text>
              <Text style={styles.meta}>
                {item.productNumber}
                {item.subcategoryName ? ` · ${item.subcategoryName}` : ""}
                {item.sellEndDate ? ` · ${t("app.products.discontinued")}` : ""}
              </Text>
            </View>
            <Text style={styles.price}>{formatUsd(item.listPrice)}</Text>
          </Pressable>
        )}
      />

      {totalPages > 1 && (
        <View style={styles.pager}>
          <Pressable disabled={page <= 1} onPress={() => setPage((p) => p - 1)} hitSlop={8}>
            <Text style={page <= 1 ? styles.pagerOff : styles.link}>‹</Text>
          </Pressable>
          <Text style={styles.meta}>
            {page} / {totalPages}
          </Text>
          <Pressable
            disabled={page >= totalPages}
            onPress={() => setPage((p) => p + 1)}
            hitSlop={8}
          >
            <Text style={page >= totalPages ? styles.pagerOff : styles.link}>›</Text>
          </Pressable>
        </View>
      )}
    </View>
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
  center: { flex: 1, alignItems: "center", justifyContent: "center" },
  container: { flex: 1, padding: 16, gap: 12, backgroundColor: colors.background },
  user: { color: colors.muted, fontSize: 13 },
  searchRow: { flexDirection: "row", gap: 8 },
  search: {
    flex: 1,
    borderWidth: 1,
    borderColor: colors.border,
    borderRadius: 8,
    paddingHorizontal: 12,
    paddingVertical: 10,
    backgroundColor: colors.surface,
  },
  add: {
    backgroundColor: colors.primary,
    borderRadius: 8,
    paddingHorizontal: 16,
    justifyContent: "center",
  },
  addText: { color: colors.onPrimary, fontWeight: "600" },
  chipBar: { flexGrow: 0 },
  chip: {
    borderWidth: 1,
    borderColor: colors.border,
    borderRadius: 999,
    paddingHorizontal: 14,
    paddingVertical: 6,
    marginRight: 8,
    backgroundColor: colors.surface,
  },
  chipOn: { backgroundColor: colors.primary, borderColor: colors.primary },
  chipText: { color: colors.text },
  chipTextOn: { color: colors.onPrimary, fontWeight: "600" },
  status: { marginTop: 16 },
  row: {
    flexDirection: "row",
    alignItems: "center",
    gap: 12,
    paddingVertical: 12,
    paddingHorizontal: 4,
    borderBottomWidth: StyleSheet.hairlineWidth,
    borderBottomColor: colors.border,
  },
  rowMain: { flex: 1 },
  name: { fontSize: 16, fontWeight: "600", color: colors.text },
  ended: { color: colors.muted },
  meta: { fontSize: 13, color: colors.muted, marginTop: 2 },
  price: { fontSize: 14, color: colors.text, fontVariant: ["tabular-nums"] },
  empty: { textAlign: "center", color: colors.muted, marginTop: 24 },
  link: { color: colors.primary, fontWeight: "600", fontSize: 16 },
  pager: { flexDirection: "row", justifyContent: "center", alignItems: "center", gap: 24 },
  pagerOff: { color: colors.border, fontSize: 16 },
});
