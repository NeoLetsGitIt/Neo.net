import { type AiRun, aiOptionLabel, useNeoText } from "@neo/react";
import { View } from "react-native";
import { Button } from "./components";

export interface AiModelPickerProps {
  /** useAiRun 의 결과. */
  ai: Pick<AiRun<never, unknown>, "options" | "selected" | "pick" | "busy">;
}

/** AI 실행 버튼 옆의 모델 선택 (웹 AiModelSelect 와 같다). 고른 모델은 한 번 쓰면 기본으로 돌아간다. */
export function AiModelPicker({ ai }: AiModelPickerProps) {
  const t = useNeoText();
  if (ai.options.length < 2) return null;
  return (
    <View
      accessibilityLabel={t("neo.ui.ai_model")}
      style={{ flexDirection: "row", flexWrap: "wrap", gap: 4 }}
    >
      {ai.options.map((o) => (
        <Button
          key={o.id}
          title={aiOptionLabel(t, o)}
          variant={o.id === ai.selected ? "secondary" : "ghost"}
          disabled={ai.busy}
          onPress={() => ai.pick(o.id)}
        />
      ))}
    </View>
  );
}
