import type { ReactNode } from "react";
import { useNeoText } from "../i18n";

export type AlertTone = "danger" | "warning" | "success" | "info";

const tones: Record<AlertTone, string> = {
  danger: "border-danger text-danger",
  warning: "border-warning text-warning",
  success: "border-success text-success",
  info: "border-line text-ink",
};

export interface AlertProps {
  /** 비어 있으면 아무것도 그리지 않는다 — `<Alert message={errors.message} />` 를 늘 둬도 된다. */
  message?: ReactNode;
  tone?: AlertTone;
  /** 주면 닫기 버튼이 생긴다. */
  onDismiss?: () => void;
}

/** 오류·알림 한 줄. Blazor 의 ResultAlert 에 해당한다. */
export function Alert({ message, tone = "danger", onDismiss }: AlertProps) {
  const t = useNeoText();
  if (message === undefined || message === null || message === "" || message === false) return null;
  return (
    <div
      role={tone === "danger" || tone === "warning" ? "alert" : "status"}
      className={`flex items-start justify-between gap-3 rounded-neo border bg-surface px-3 py-2 text-sm ${tones[tone]}`}
    >
      <span>{message}</span>
      {onDismiss && (
        <button
          type="button"
          aria-label={t("neo.ui.close")}
          onClick={onDismiss}
          className="text-muted hover:text-ink"
        >
          ×
        </button>
      )}
    </div>
  );
}

/** 불러오는 중 표시. 문구를 주지 않으면 neo.ui.loading. */
export function Loading({ children }: { children?: ReactNode }) {
  const t = useNeoText();
  return (
    <p role="status" className="text-sm text-muted">
      {children ?? t("neo.ui.loading")}
    </p>
  );
}
