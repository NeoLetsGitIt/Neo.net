//#if (useSample)
import { currentUserQueryOptions, queryKeyStartsWith } from "@neo/react";
//#else
import { currentUserQueryOptions } from "@neo/react";
//#endif
import { type UserDto, useGetMe } from "@neo/starter-api";

export interface Session {
  user: UserDto | null;
  isLoading: boolean;
}

/** 현재 로그인 사용자. 서버의 쿠키 로그인 상태를 /api/account/me 로 확인한다 (401 = 로그인 안 함). */
export function useSession(): Session {
  const me = useGetMe({ query: currentUserQueryOptions });
  return { user: me.data ?? null, isLoading: me.isPending && !me.isError };
}

//#if (useSample)
/** 항목 목록·상세 캐시를 모두 무효화하는 조건 (쿼리 키가 "/api/items" 로 시작). */
export const isItemsQuery = queryKeyStartsWith("/api/items");
//#endif
