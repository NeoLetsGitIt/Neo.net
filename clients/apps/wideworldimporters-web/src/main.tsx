import { configureNeoClient } from "@neo/client";
import { NeoI18nProvider } from "@neo/react";
import { wideWorldImportersCatalogs } from "@neo/wideworldimporters-api/i18n";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { StrictMode } from "react";
import { createRoot } from "react-dom/client";
import { BrowserRouter } from "react-router";
import { App } from "./App";
import "./index.css";

// 같은 출처(서버의 /app 또는 Vite 프록시)라 주소는 비워 두고 쿠키를 함께 보낸다.
configureNeoClient({ baseUrl: "", credentials: "include" });

const queryClient = new QueryClient({
  defaultOptions: { queries: { staleTime: 30_000 } },
});

const root = document.getElementById("root");
if (!root) throw new Error("#root 요소가 없습니다");

createRoot(root).render(
  <StrictMode>
    <QueryClientProvider client={queryClient}>
      <NeoI18nProvider catalogs={wideWorldImportersCatalogs}>
        <BrowserRouter basename="/app">
          <App />
        </BrowserRouter>
      </NeoI18nProvider>
    </QueryClientProvider>
  </StrictMode>,
);
