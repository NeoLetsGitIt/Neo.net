import { type HeroDto, useGetHeroes } from "@neo/heroes-api";
import { colors, ErrorText, useNeoSession } from "@neo/react-native";
import { Link, Stack, useRouter } from "expo-router";
import { useState } from "react";
import {
  ActivityIndicator,
  FlatList,
  Pressable,
  StyleSheet,
  Text,
  TextInput,
  View,
} from "react-native";
import { LoginForm } from "@/components/login-form";
import { useI18n } from "@/lib/i18n";

// 로그인했으면 히어로 목록, 아니면 로그인 화면 — MAUI 앱과 같은 구성.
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
  return <HeroList />;
}

function HeroList() {
  const { t } = useI18n();
  const { session, signOut } = useNeoSession();
  const router = useRouter();
  const [search, setSearch] = useState("");
  const [q, setQ] = useState("");
  const heroes = useGetHeroes({ q: q || undefined, page: 1, size: 50 });

  return (
    <View style={styles.container}>
      <Stack.Screen
        options={{
          headerTitle: t("app.heroes.title"),
          headerRight: () => (
            <Pressable onPress={() => void signOut()} hitSlop={8} accessibilityRole="button">
              <Text style={styles.link}>{t("app.heroes.logout")}</Text>
            </Pressable>
          ),
        }}
      />
      <Text style={styles.user}>{session?.name}</Text>
      <View style={styles.searchRow}>
        <TextInput
          value={search}
          onChangeText={setSearch}
          onSubmitEditing={() => setQ(search.trim())}
          placeholder={t("app.heroes.search")}
          returnKeyType="search"
          style={styles.search}
        />
        <Link href="/hero/new" asChild>
          <Pressable style={styles.add} accessibilityRole="button">
            <Text style={styles.addText}>{t("app.heroes.add")}</Text>
          </Pressable>
        </Link>
      </View>

      {heroes.isPending && <ActivityIndicator style={styles.status} />}
      {heroes.isError && <ErrorText>{t("app.common.api_error")}</ErrorText>}

      <FlatList<HeroDto>
        data={heroes.data?.items ?? []}
        keyExtractor={(item) => String(item.id)}
        refreshing={heroes.isRefetching}
        onRefresh={() => void heroes.refetch()}
        ListEmptyComponent={
          heroes.isSuccess ? <Text style={styles.empty}>{t("app.heroes.empty")}</Text> : undefined
        }
        renderItem={({ item }) => (
          <Pressable
            style={styles.row}
            onPress={() => router.push({ pathname: "/hero/[id]", params: { id: String(item.id) } })}
          >
            <Text style={styles.name}>{item.heroName}</Text>
            <Text style={styles.meta}>
              {[item.firstName, item.lastName].filter(Boolean).join(" ")} · {item.comicName}
            </Text>
          </Pressable>
        )}
      />
    </View>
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
  status: { marginTop: 16 },
  row: {
    paddingVertical: 12,
    paddingHorizontal: 4,
    borderBottomWidth: StyleSheet.hairlineWidth,
    borderBottomColor: colors.border,
  },
  name: { fontSize: 16, fontWeight: "600", color: colors.text },
  meta: { fontSize: 13, color: colors.muted, marginTop: 2 },
  empty: { textAlign: "center", color: colors.muted, marginTop: 24 },
  link: { color: colors.primary, fontWeight: "600" },
});
