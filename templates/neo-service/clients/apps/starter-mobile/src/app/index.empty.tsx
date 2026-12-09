import { colors, useNeoSession } from "@neo/react-native";
import { Stack } from "expo-router";
import { ActivityIndicator, Pressable, StyleSheet, Text, View } from "react-native";
import { LoginForm } from "@/components/login-form";
import { useI18n } from "@/lib/i18n";

// 로그인했으면 첫 화면, 아니면 로그인 화면. 서비스 화면을 여기서부터 만든다.
export default function HomeScreen() {
  const { t } = useI18n();
  const { session, ready, signOut } = useNeoSession();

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
        <Stack.Screen options={{ headerTitle: t("app.login.title"), headerRight: () => null }} />
        <LoginForm />
      </>
    );
  }
  return (
    <View style={styles.container}>
      <Stack.Screen
        options={{
          headerTitle: t("app.home.title"),
          headerRight: () => (
            <Pressable onPress={() => void signOut()} hitSlop={8} accessibilityRole="button">
              <Text style={styles.link}>{t("app.login.logout")}</Text>
            </Pressable>
          ),
        }}
      />
      <Text style={styles.user}>{session.name}</Text>
      <Text style={styles.text}>{t("app.home.text")}</Text>
    </View>
  );
}

const styles = StyleSheet.create({
  center: { flex: 1, alignItems: "center", justifyContent: "center" },
  container: { flex: 1, padding: 16, gap: 12, backgroundColor: colors.background },
  user: { color: colors.muted, fontSize: 13 },
  text: { fontSize: 16, color: colors.text },
  link: { color: colors.primary, fontWeight: "600" },
});
