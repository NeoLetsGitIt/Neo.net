import { isApiError } from "@neo/client";

/**
 * 401·403 은 "로그인 안 함 / 권한 없음"이라는 답이지 일시적인 실패가 아니므로 다시 시도하지 않는다.
 * 그 밖의 실패는 두 번까지 다시 시도한다. `useGetMe({ query: { retry: retryUnlessUnauthorized } })`
 */
export function retryUnlessUnauthorized(failureCount: number, error: unknown): boolean {
  if (isApiError(error) && (error.status === 401 || error.status === 403)) return false;
  return failureCount < 2;
}

/**
 * 현재 사용자 조회(/api/account/me) 옵션. `useGetMe({ query: currentUserQueryOptions })`
 * 서버의 쿠키 로그인 상태를 1분 동안 캐시하고, 401 은 다시 묻지 않는다.
 */
export const currentUserQueryOptions = {
  retry: retryUnlessUnauthorized,
  staleTime: 60_000,
} as const;

/**
 * 쿼리 키가 주소로 시작하는 조회만 고르는 조건 — 생성된 훅(orval)의 쿼리 키 첫 요소는 요청 주소다.
 * 저장 뒤 목록·상세를 함께 새로 고칠 때: `queryClient.invalidateQueries({ predicate: queryKeyStartsWith("/api/heroes") })`
 */
export function queryKeyStartsWith(
  prefix: string,
): (query: { queryKey: readonly unknown[] }) => boolean {
  return (query) => {
    const first = query.queryKey[0];
    return typeof first === "string" && first.startsWith(prefix);
  };
}
