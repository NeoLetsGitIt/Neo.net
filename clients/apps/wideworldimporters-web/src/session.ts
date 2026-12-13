import { currentUserQueryOptions, queryKeyStartsWith } from "@neo/react";
import { type UserDto, useGetMe } from "@neo/wideworldimporters-api";

export interface Session {
  user: UserDto | null;
  isLoading: boolean;
}

/** 현재 로그인 사용자. 서버의 쿠키 로그인 상태를 /api/account/me 로 확인한다 (401 = 로그인 안 함). */
export function useSession(): Session {
  const me = useGetMe({ query: currentUserQueryOptions });
  return { user: me.data ?? null, isLoading: me.isPending && !me.isError };
}

/** 재고 품목 목록·상세 캐시를 모두 무효화하는 조건 (쿼리 키가 "/api/stock-items" 로 시작). */
export const isStockItemsQuery = queryKeyStartsWith("/api/stock-items");
