import { NeoSessionProvider, screenOptions, statusBarStyle } from "@neo/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { Stack } from "expo-router";
import { StatusBar } from "expo-status-bar";
import { I18nProvider } from "@/lib/i18n";
import { apiUrl } from "@/lib/api-url";

const queryClient = new QueryClient({
  defaultOptions: { queries: { staleTime: 30_000 } },
});

export default function RootLayout() {
  return (
    <QueryClientProvider client={queryClient}>
      <I18nProvider>
        <NeoSessionProvider apiUrl={apiUrl} storageKey="neo.starter.session">
          <Stack screenOptions={screenOptions} />
          <StatusBar style={statusBarStyle} />
        </NeoSessionProvider>
      </I18nProvider>
    </QueryClientProvider>
  );
}
