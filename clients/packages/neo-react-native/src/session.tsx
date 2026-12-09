import { configureNeoClient } from "@neo/client";
import { useQueryClient } from "@tanstack/react-query";
import * as SecureStore from "expo-secure-store";
import {
  createContext,
  type ReactNode,
  useCallback,
  useContext,
  useEffect,
  useMemo,
  useRef,
  useState,
} from "react";
import { Platform } from "react-native";
import { parseStoredSession, type StoredSession } from "./session-core";

export interface NeoSession {
  /** 로그인 정보. 로그인하지 않았으면 null. */
  session: StoredSession | null;
  /** 저장소에서 이전 로그인을 다 읽었는가. false 인 동안은 로딩 화면을 보여 준다. */
  ready: boolean;
  /** 서버 주소 (소셜 로그인 등에 쓴다). */
  apiUrl: string;
  signIn(session: StoredSession): Promise<void>;
  signOut(): Promise<void>;
}

export interface NeoSessionProviderProps {
  /** API 서버 주소. 예: process.env.EXPO_PUBLIC_API_URL || devServerApiUrl(5190) */
  apiUrl: string;
  /** 저장소 키. 앱마다 다르게 둔다. 기본 "neo.session". */
  storageKey?: string;
  children: ReactNode;
}

interface KeyValueStore {
  get(key: string): Promise<string | null>;
  set(key: string, value: string): Promise<void>;
  remove(key: string): Promise<void>;
}

// 네이티브는 암호화 저장소(Keychain/Keystore), 웹 미리보기는 localStorage.
function storage(): KeyValueStore {
  if (Platform.OS === "web") {
    const local = (globalThis as { localStorage?: Storage }).localStorage;
    return {
      get: async (key) => local?.getItem(key) ?? null,
      set: async (key, value) => local?.setItem(key, value),
      remove: async (key) => local?.removeItem(key),
    };
  }
  return {
    get: (key) => SecureStore.getItemAsync(key),
    set: (key, value) => SecureStore.setItemAsync(key, value),
    remove: (key) => SecureStore.deleteItemAsync(key),
  };
}

const SessionContext = createContext<NeoSession | null>(null);

/**
 * 앱의 JWT 로그인 상태 — MAUI 앱의 AuthSession 과 같은 역할.
 * - @neo/client 요청에 Authorization: Bearer 를 붙인다 (앱은 쿠키가 아니라 JWT 로 인증한다).
 * - 로그인 정보는 암호화 저장소에 두고, 앱을 다시 열면 만료 전까지 이어 쓴다.
 * - 서버가 401 을 돌려주면 로그아웃하고 캐시를 비운다 (이전 사용자의 데이터가 남지 않게).
 * QueryClientProvider 안에 둔다.
 */
export function NeoSessionProvider({
  apiUrl,
  storageKey = "neo.session",
  children,
}: NeoSessionProviderProps) {
  const queryClient = useQueryClient();
  const [session, setSession] = useState<StoredSession | null>(null);
  const [ready, setReady] = useState(false);
  const current = useRef<StoredSession | null>(null);
  const store = useMemo(storage, []);

  const signOut = useCallback(async () => {
    current.current = null;
    setSession(null);
    await store.remove(storageKey);
    queryClient.clear();
  }, [queryClient, store, storageKey]);

  const signIn = useCallback(
    async (next: StoredSession) => {
      current.current = next;
      setSession(next);
      await store.set(storageKey, JSON.stringify(next));
      await queryClient.invalidateQueries();
    },
    [queryClient, store, storageKey],
  );

  useEffect(() => {
    configureNeoClient({
      baseUrl: apiUrl,
      credentials: "omit",
      getToken: () => current.current?.accessToken,
      onUnauthorized: () => {
        if (current.current) void signOut();
      },
    });
    let cancelled = false;
    void store
      .get(storageKey)
      .catch(() => null)
      .then((raw) => {
        if (cancelled) return;
        const saved = parseStoredSession(raw);
        if (saved) {
          current.current = saved;
          setSession(saved);
        }
        setReady(true);
      });
    return () => {
      cancelled = true;
    };
  }, [apiUrl, signOut, store, storageKey]);

  const value = useMemo(
    () => ({ session, ready, apiUrl, signIn, signOut }),
    [session, ready, apiUrl, signIn, signOut],
  );
  return <SessionContext.Provider value={value}>{children}</SessionContext.Provider>;
}

export function useNeoSession(): NeoSession {
  const value = useContext(SessionContext);
  if (!value) throw new Error("NeoSessionProvider 가 없습니다");
  return value;
}
