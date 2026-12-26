import { type AiSettings, aiRoutes, getAiSettings, type OnDeviceAi } from "@neo/client";
import { useCallback, useEffect, useRef, useState } from "react";
import type { NeoI18n } from "./i18n";
import { retryUnlessUnauthorized } from "./query";

/** 모델 선택 설정 조회. `useQuery(aiSettingsQueryOptions)` */
export const aiSettingsQueryOptions = {
  queryKey: [aiRoutes.settings],
  queryFn: getAiSettings,
  retry: retryUnlessUnauthorized,
  staleTime: 60_000,
};

const DEVICE = "device";

export interface AiModelOption {
  /** pick 에 넣는 값: "device" 또는 서버 모델 이름. */
  id: string;
  title: string;
  /** device = 기기 안의 AI, default = 기본 모델, once = 고른 한 번만 쓰는 모델. */
  kind: "device" | "default" | "once";
}

export interface AiRunOptions<I, T> {
  /** aiSettingsQueryOptions 의 결과. 아직 없으면 서버의 기본 모델로 부른다. */
  settings: AiSettings | undefined;
  /**
   * 서버에 맡긴다. model 이 없으면 서버 설정의 기본(저가) 모델이다.
   * 기기 밖으로 나가면 안 되는 내용이면 주지 않는다 — 기기 안의 AI 만 쓰고, 없으면 실패한다.
   */
  server?: (input: I, model: string | undefined) => Promise<T>;
  /**
   * 기기 안의 AI 로 한다. 답이 쓸 만하지 않으면 던진다 — 그러면 서버의 기본 모델이 다시 한다.
   * 사진 속 표처럼 작은 모델이 자주 틀리는 일에는 주지 않는다.
   */
  device?: { ai: OnDeviceAi; run: (input: I, ai: OnDeviceAi) => Promise<T> };
}

export interface AiRun<I, T> {
  /** 고를 수 있는 것 (첫 번째가 기본). 화면은 AiModelSelect(웹) · AiModelPicker(앱) 가 그린다. */
  options: readonly AiModelOption[];
  /** 지금 고른 것의 id. */
  selected: string;
  /** 다음 실행 한 번에 쓸 것을 고른다. */
  pick: (id: string) => void;
  busy: boolean;
  /** 마지막 결과를 만든 것의 id ("device" 또는 모델 이름). 서버로 넘어갔으면 서버 모델이다. */
  used: string | undefined;
  /** 실행한다. 성공하든 실패하든 끝나면 선택이 기본으로 돌아간다. */
  run: (input: I) => Promise<T>;
}

/**
 * AI 실행 버튼 하나의 모델 순서: 기기 안의 AI → 서버의 저가 모델 → (고른 한 번만) 고가 모델.
 * <code>
 * const settings = useQuery(aiSettingsQueryOptions);
 * const ai = useAiRun({ settings: settings.data, server: (text: string, model) => summarize({ text, model }) });
 * <Button disabled={ai.busy} onClick={() => ai.run(text).then(setSummary, errors.capture)}>요약</Button>
 * <AiModelSelect ai={ai} />
 * </code>
 */
export function useAiRun<I, T>(options: AiRunOptions<I, T>): AiRun<I, T> {
  const latest = useRef(options);
  latest.current = options;
  const { settings, device, server } = options;
  const [ready, setReady] = useState(false);
  const [picked, setPicked] = useState<string>();
  const [used, setUsed] = useState<string>();
  const [busy, setBusy] = useState(false);

  const deviceAi = settings?.onDevice ? device?.ai : undefined;
  const hasDevice = !!deviceAi;
  // 기기 확인은 한 번이면 된다. ai 를 렌더마다 새로 만들어도 다시 묻지 않게 있고 없음만 본다
  useEffect(() => {
    let alive = true;
    setReady(false);
    if (hasDevice)
      latest.current.device?.ai.available().then(
        (yes) => alive && setReady(yes),
        () => {},
      );
    return () => {
      alive = false;
    };
  }, [hasDevice]);

  const list: AiModelOption[] = [];
  if (deviceAi && ready) list.push({ id: DEVICE, title: "", kind: "device" });
  const models = (server && settings?.models) || [];
  for (const m of [...models].sort((a, b) => rank(a.name) - rank(b.name)))
    list.push({
      id: m.name,
      title: m.title,
      kind: list.length === 0 ? "default" : "once",
    });
  function rank(name: string) {
    return name === settings?.model ? 0 : 1;
  }
  const selected = list.find((o) => o.id === picked)?.id ?? list[0]?.id ?? "";

  const running = useRef(false);
  const run = useCallback(
    async (input: I): Promise<T> => {
      // 버튼을 두 번 눌러 요금이 두 번 나가지 않게
      if (running.current) throw new Error("이미 실행 중입니다.");
      running.current = true;
      setBusy(true);
      const { server, device: d, settings: s } = latest.current;
      try {
        if (selected === DEVICE && d) {
          try {
            const result = await d.run(input, d.ai);
            setUsed(DEVICE);
            return result;
          } catch (error) {
            if (!server || !s?.model) throw error;
          }
        }
        if (!server) throw new Error("이 기기에서는 AI 를 쓸 수 없습니다.");
        // 기본 모델은 이름을 보내지 않는다 — 그사이 서버 설정이 바뀌면 바뀐 기본을 따른다
        const model = selected === DEVICE || selected === s?.model ? undefined : selected;
        const result = await server(input, model || undefined);
        setUsed(model || s?.model);
        return result;
      } finally {
        running.current = false;
        setPicked(undefined);
        setBusy(false);
      }
    },
    [selected],
  );

  return { options: list, selected, pick: setPicked, busy, used, run };
}

/** 선택지에 보일 문구. */
export function aiOptionLabel(t: NeoI18n["t"], option: AiModelOption): string {
  if (option.kind === "device") return t("neo.ui.ai_device");
  return t(option.kind === "default" ? "neo.ui.ai_default" : "neo.ui.ai_once", option.title);
}
