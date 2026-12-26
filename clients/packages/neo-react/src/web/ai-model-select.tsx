import { type AiRun, aiOptionLabel } from "../ai";
import { useNeoText } from "../i18n";

export interface AiModelSelectProps {
  /** useAiRun 의 결과. */
  ai: Pick<AiRun<never, unknown>, "options" | "selected" | "pick" | "busy">;
  className?: string;
}

/** AI 실행 버튼 옆의 모델 선택. 고른 모델은 한 번 쓰면 기본으로 돌아간다. 고를 것이 하나면 그리지 않는다. */
export function AiModelSelect({ ai, className }: AiModelSelectProps) {
  const t = useNeoText();
  if (ai.options.length < 2) return null;
  return (
    <select
      aria-label={t("neo.ui.ai_model")}
      value={ai.selected}
      disabled={ai.busy}
      onChange={(e) => ai.pick(e.target.value)}
      className={
        className ?? "rounded-neo border border-line bg-surface px-3 py-2 text-sm outline-none"
      }
    >
      {ai.options.map((o) => (
        <option key={o.id} value={o.id}>
          {aiOptionLabel(t, o)}
        </option>
      ))}
    </select>
  );
}
