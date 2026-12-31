import { useNeoI18n } from "@neo/react";
import { LanguageSelect } from "@neo/react/web";
import { useCookieLogout } from "@neo/starter-api";
import { Button } from "@neo/ui";
import { useQueryClient } from "@tanstack/react-query";
import { useEffect } from "react";
import { Link, Navigate, Outlet, Route, Routes } from "react-router";
import app from "../app.json";
//#if (useSample)
import { ItemEditPage } from "./pages/ItemEditPage";
import { ItemsPage } from "./pages/ItemsPage";
//#else
import { HomePage } from "./pages/HomePage";
//#endif
import { LoginPage } from "./pages/LoginPage";
import { useSession } from "./session";

export function App() {
  return (
    <Routes>
      <Route element={<Layout />}>
//#if (useSample)
        <Route index element={<Navigate to="/items" replace />} />
        <Route path="items" element={<ItemsPage />} />
        <Route path="items/new" element={<ItemEditPage />} />
        <Route path="items/:id" element={<ItemEditPage />} />
//#else
        <Route index element={<HomePage />} />
//#endif
        <Route path="login" element={<LoginPage />} />
        <Route path="*" element={<Navigate to="/" replace />} />
      </Route>
    </Routes>
  );
}

function Layout() {
  const { t } = useNeoI18n();
  useEffect(() => {
    document.title = t(app.name);
  }, [t]);
  const { user } = useSession();
  const queryClient = useQueryClient();
  const logout = useCookieLogout({ mutation: { onSuccess: () => queryClient.resetQueries() } });

  return (
    <div className="min-h-screen">
      <header className="border-b border-line bg-surface">
        <div className="mx-auto flex max-w-3xl items-center gap-4 px-4 py-3">
          <Link to="/" className="font-bold">
            {t(app.name)}
          </Link>
          <span className="flex-1" />
          <LanguageSelect />
          {user ? (
            <>
              <span className="text-sm text-muted">{user.displayName ?? user.email}</span>
              <Button variant="ghost" onClick={() => logout.mutate()} disabled={logout.isPending}>
                {t("app.login.logout")}
              </Button>
            </>
          ) : (
            <Link to="/login" className="text-sm text-primary hover:underline">
              {t("app.login.title")}
            </Link>
          )}
        </div>
      </header>
      <main className="mx-auto max-w-3xl px-4 py-8">
        <Outlet />
      </main>
    </div>
  );
}
