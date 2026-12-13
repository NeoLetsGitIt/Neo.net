/**
 * 쪽 번호 창 — 현재 쪽을 가운데에 두고 최대 size 개. Blazor Pager 와 같은 계산이다.
 * pageWindow(5, 20) → [3, 4, 5, 6, 7], pageWindow(1, 3) → [1, 2, 3]
 */
export function pageWindow(page: number, totalPages: number, size = 5): number[] {
  if (totalPages < 1) return [];
  const start = Math.max(1, Math.min(page - Math.floor(size / 2), totalPages - size + 1));
  const end = Math.min(totalPages, start + size - 1);
  return Array.from({ length: end - start + 1 }, (_, i) => start + i);
}

/** 서버 PagedResult 의 쪽 정보 (생성된 *PagedResult 타입이 모두 이 모양이다). */
export interface PageInfo {
  page: number;
  totalPages: number;
  hasPrevious?: boolean;
  hasNext?: boolean;
}
