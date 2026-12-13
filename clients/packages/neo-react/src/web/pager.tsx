import { buttonClass } from "@neo/ui";
import { useNeoText } from "../i18n";
import { pageWindow } from "../paging";

export interface PagerProps {
  /** 현재 쪽 (1부터). */
  page: number;
  totalPages: number;
  onPageChange: (page: number) => void;
  /** 보여 줄 쪽 번호 수. 기본 5. */
  window?: number;
}

/**
 * 쪽 이동. Blazor 의 Pager 와 같다: 쪽이 하나뿐이면 그리지 않는다.
 * <code><Pager page={data.page} totalPages={data.totalPages} onPageChange={p => go({ page: p })} /></code>
 */
export function Pager({ page, totalPages, onPageChange, window = 5 }: PagerProps) {
  const t = useNeoText();
  if (totalPages <= 1) return null;
  const go = (target: number) => {
    if (target >= 1 && target <= totalPages && target !== page) onPageChange(target);
  };

  return (
    <nav aria-label="pages" className="flex items-center justify-center gap-1 text-sm">
      <button
        type="button"
        className={buttonClass("secondary", "px-3")}
        disabled={page <= 1}
        onClick={() => go(page - 1)}
      >
        {t("neo.ui.previous")}
      </button>
      {pageWindow(page, totalPages, window).map((p) => (
        <button
          key={p}
          type="button"
          aria-current={p === page ? "page" : undefined}
          className={buttonClass(p === page ? "primary" : "ghost", "min-w-9 px-3")}
          onClick={() => go(p)}
        >
          {p}
        </button>
      ))}
      <button
        type="button"
        className={buttonClass("secondary", "px-3")}
        disabled={page >= totalPages}
        onClick={() => go(page + 1)}
      >
        {t("neo.ui.next")}
      </button>
    </nav>
  );
}
