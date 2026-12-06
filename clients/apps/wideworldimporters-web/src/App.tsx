import { useNeoI18n } from "@neo/react";
import { LanguageSelect } from "@neo/react/web";
import { Button } from "@neo/ui";
import { useCookieLogout } from "@neo/wideworldimporters-api";
import { useQueryClient } from "@tanstack/react-query";
import { Link, Navigate, Outlet, Route, Routes } from "react-router";
import { LoginPage } from "./pages/LoginPage";
import { StockItemEditPage } from "./pages/StockItemEditPage";
import { StockItemListPage } from "./pages/StockItemListPage";
import { useSession } from "./session";

export function App() {
  return (
    <Routes>
      <Route element={<Layout />}>
        <Route index element={<Navigate to="/stock-items" replace />} />
        <Route path="stock-items" element={<StockItemListPage />} />
        <Route path="stock-items/new" element={<StockItemEditPage />} />
        <Route path="stock-items/:id" element={<StockItemEditPage />} />
        <Route path="login" element={<LoginPage />} />
        <Route path="*" element={<Navigate to="/stock-items" replace />} />
      </Route>
    </Routes>
  );
}

function Layout() {
  const { t } = useNeoI18n();
  const { user } = useSession();
  const queryClient = useQueryClient();
  const logout = useCookieLogout({
    mutation: {
      // 다른 사용자가 이어서 로그인해도 이전 데이터가 보이지 않도록 캐시를 비운다.
      onSuccess: () => queryClient.resetQueries(),
    },
  });

  return (
    <div className="min-h-screen">
      <header className="border-b border-line bg-surface">
        <div className="mx-auto flex max-w-5xl items-center gap-4 px-4 py-3">
          <Link to="/stock-items" className="font-bold">
            {t("app.brand")}
          </Link>
          <span className="flex-1" />
          <LanguageSelect />
          {user ? (
            <>
              <span className="text-sm text-muted">{user.displayName ?? user.email}</span>
              <Button variant="ghost" onClick={() => logout.mutate()} disabled={logout.isPending}>
                {t("app.stock.logout")}
              </Button>
            </>
          ) : (
            <Link to="/login" className="text-sm text-primary hover:underline">
              {t("neo.login.signin")}
            </Link>
          )}
        </div>
      </header>
      <main className="mx-auto max-w-5xl px-4 py-8">
        <Outlet />
      </main>
    </div>
  );
}
