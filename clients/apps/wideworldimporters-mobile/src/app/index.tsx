import { colors, ErrorText, useNeoSession } from "@neo/react-native";
import {
  type StockItemDto,
  useGetStockItemLookups,
  useGetStockItems,
} from "@neo/wideworldimporters-api";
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

const PAGE_SIZE = 30;

// 로그인했으면 재고 품목 목록, 아니면 로그인 화면 — MAUI 앱과 같은 구성.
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
  return <StockItemList />;
}

function StockItemList() {
  const { t, locale } = useI18n();
  const { session, signOut } = useNeoSession();
  const router = useRouter();
  const [search, setSearch] = useState("");
  const [q, setQ] = useState("");
  const [supplierId, setSupplierId] = useState<number | undefined>();
  const [page, setPage] = useState(1);
  const lookups = useGetStockItemLookups();
  const items = useGetStockItems({ q: q || undefined, supplierId, page, size: PAGE_SIZE });
  const totalPages = items.data?.totalPages ?? 0;
  const number = new Intl.NumberFormat(locale, {
    minimumFractionDigits: 2,
    maximumFractionDigits: 2,
  });

  const pickSupplier = (id: number | undefined) => {
    setSupplierId(id);
    setPage(1);
  };

  return (
    <View style={styles.container}>
      <Stack.Screen
        options={{
          headerTitle: t("app.stock.title"),
          headerRight: () => (
            <Pressable onPress={() => void signOut()} hitSlop={8} accessibilityRole="button">
              <Text style={styles.link}>{t("app.stock.logout")}</Text>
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
          placeholder={t("app.stock.search")}
          returnKeyType="search"
          style={styles.search}
        />
        <Link href="/item/new" asChild>
          <Pressable style={styles.add} accessibilityRole="button">
            <Text style={styles.addText}>{t("app.stock.add")}</Text>
          </Pressable>
        </Link>
      </View>

      <ScrollView horizontal showsHorizontalScrollIndicator={false} style={styles.chipBar}>
        <Chip
          label={t("app.stock.all_suppliers")}
          on={supplierId === undefined}
          onPress={() => pickSupplier(undefined)}
        />
        {lookups.data?.suppliers.map((s) => (
          <Chip
            key={s.id}
            label={s.name}
            on={supplierId === s.id}
            onPress={() => pickSupplier(s.id)}
          />
        ))}
      </ScrollView>

      {items.isPending && <ActivityIndicator style={styles.status} />}
      {items.isError && <ErrorText>{t("app.common.api_error")}</ErrorText>}

      <FlatList<StockItemDto>
        data={items.data?.items ?? []}
        keyExtractor={(item) => String(item.id)}
        refreshing={items.isRefetching}
        onRefresh={() => void items.refetch()}
        ListEmptyComponent={
          items.isSuccess ? <Text style={styles.empty}>{t("app.stock.empty")}</Text> : undefined
        }
        renderItem={({ item }) => (
          <Pressable
            style={styles.row}
            onPress={() => router.push({ pathname: "/item/[id]", params: { id: String(item.id) } })}
          >
            <View style={styles.rowMain}>
              <Text style={styles.name}>{item.name}</Text>
              <Text style={styles.meta}>
                {item.supplierName}
                {item.isChillerStock ? ` · ${t("app.stock.chiller")}` : ""}
              </Text>
            </View>
            <Text style={styles.price}>{number.format(item.unitPrice)}</Text>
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
  meta: { fontSize: 13, color: colors.muted, marginTop: 2 },
  price: { fontSize: 14, color: colors.text, fontVariant: ["tabular-nums"] },
  empty: { textAlign: "center", color: colors.muted, marginTop: 24 },
  link: { color: colors.primary, fontWeight: "600", fontSize: 16 },
  pager: { flexDirection: "row", justifyContent: "center", alignItems: "center", gap: 24 },
  pagerOff: { color: colors.border, fontSize: 16 },
});
