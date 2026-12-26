import { NeoSessionProvider, screenOptions, statusBarStyle } from "@neo/react-native";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { Stack } from "expo-router";
import { StatusBar } from "expo-status-bar";
import { apiUrl } from "@/lib/api-url";
import { I18nProvider } from "@/lib/i18n";

const queryClient = new QueryClient({
  defaultOptions: { queries: { staleTime: 30_000 } },
});

export default function RootLayout() {
  return (
    <QueryClientProvider client={queryClient}>
      <I18nProvider>
        <NeoSessionProvider apiUrl={apiUrl} storageKey="neo.wideworldimporters.session">
          <Stack screenOptions={screenOptions} />
          <StatusBar style={statusBarStyle} />
        </NeoSessionProvider>
      </I18nProvider>
    </QueryClientProvider>
  );
}
