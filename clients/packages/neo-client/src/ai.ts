import { neoFetch } from "./index";

/**
 * AI 모델 순서 — 기기 안의 AI(무료) → 서버의 저가 모델(기본) → 고가 모델(고른 한 번만).
 * 서버 쪽은 C# Neo.Ai (설정 Neo:Ai), 화면은 @neo/react 의 useAiRun 이 이것을 쓴다.
 */

/** 주소는 C# Neo.Ai.Contracts.AiRoutes 와 같다. */
export const aiRoutes = { settings: "/api/ai/settings" } as const;

export interface AiModel {
  /** 요청에 넣는 이름 (haiku · sonnet). */
  name: string;
  /** 화면에 보이는 이름. */
  title: string;
  /** 줄이지 않고 받는 사진의 긴 쪽 (픽셀) · 28×28 픽셀 칸 수. 서버 설정 Neo:Ai:Models 에서 온다. */
  imageMaxEdge?: number;
  imageMaxTokens?: number;
}

export interface AiSettings {
  /** 고르지 않았을 때 쓰는 저가 모델. 서버에 API 키가 없으면 빈 문자열. */
  model: string;
  /** 기기 안의 AI 를 먼저 써도 되는가. */
  onDevice: boolean;
  /** 고를 수 있는 서버 모델 (싼 것부터). */
  models: readonly AiModel[];
}

/** 모델 선택 설정 (서버 MapNeoAiEndpoints). */
export const getAiSettings = () => neoFetch<AiSettings>(aiRoutes.settings);

/**
 * 사진을 모델이 줄이지 않고 그대로 받는 가장 큰 크기 (비율은 그대로). 넘으면 모델이 줄여서 답의 좌표가 어긋난다.
 * 같은 사진을 고가 모델로 다시 볼 수 있으므로 고를 수 있는 모델이 모두 받는 크기로 한다.
 */
export function fitAiImage(
  photo: { width: number; height: number },
  models: readonly AiModel[] = [],
): { width: number; height: number } {
  const edge = Math.min(...models.map((m) => m.imageMaxEdge ?? 2576), 2576);
  const tokens = Math.min(...models.map((m) => m.imageMaxTokens ?? 4784), 4784);
  const long = Math.max(photo.width, photo.height);
  for (let e = Math.min(long, edge); ; e--) {
    const width = Math.max(1, Math.round((photo.width * e) / long));
    const height = Math.max(1, Math.round((photo.height * e) / long));
    if (e <= 1 || Math.ceil(width / 28) * Math.ceil(height / 28) <= tokens)
      return { width, height };
  }
}

/* ---------- 기기 안의 AI ---------- */

export interface OnDeviceRequest {
  prompt: string;
  system?: string;
  /** 답을 맞출 JSON 스키마. 작은 모델은 어길 수 있으니 parseAiJson 으로 읽고 값을 확인한다. */
  schema?: Record<string, unknown>;
  /** 사진 (브라우저만). */
  image?: Blob;
}

/** 기기 안에서 도는 모델 하나. 다른 엔진을 쓰려면 이 모양으로 만들어 넘긴다. */
export interface OnDeviceAi {
  /** 지금 이 기기에서 바로 쓸 수 있는가. 오류를 던지지 않는다. */
  available(): Promise<boolean>;
  ask(request: OnDeviceRequest): Promise<string>;
}

/** AI 답에서 JSON 을 읽는다 (앞뒤 설명이나 ``` 를 붙이는 작은 모델이 있다). 못 읽으면 던진다. */
export function parseAiJson<T>(text: string): T {
  const start = text.search(/[[{]/);
  const end = Math.max(text.lastIndexOf("}"), text.lastIndexOf("]"));
  if (start < 0 || end < start) throw new SyntaxError("AI 답에 JSON 이 없습니다.");
  return JSON.parse(text.slice(start, end + 1)) as T;
}

type LanguageModelOptions = {
  expectedInputs: { type: string; languages?: string[] }[];
  expectedOutputs: { type: string; languages?: string[] }[];
  initialPrompts?: { role: "system"; content: string }[];
};
interface LanguageModelLike {
  availability(options: LanguageModelOptions): Promise<string>;
  create(options: LanguageModelOptions): Promise<{
    prompt(
      messages: { role: "user"; content: { type: string; value: unknown }[] }[],
      options?: { responseConstraint?: Record<string, unknown> },
    ): Promise<string>;
    destroy(): void;
  }>;
}

/**
 * 브라우저에 든 AI (Chrome 의 Prompt API, https://developer.chrome.com/docs/ai/prompt-api).
 * 모델이 이미 받아져 있을 때만 쓴다 — 수 GB 를 말없이 내려받지 않는다.
 * languages 에 이 기능이 읽고 쓰는 언어를 적는다. 브라우저가 지원하지 않는 언어면 쓰지 않고 서버 모델로 간다.
 */
export function browserOnDeviceAi(options: {
  languages: string[];
  /** 사진도 읽는가. */
  image?: boolean;
}): OnDeviceAi {
  const model = () => (globalThis as { LanguageModel?: LanguageModelLike }).LanguageModel;
  const text = { type: "text", languages: options.languages };
  const base: LanguageModelOptions = {
    expectedInputs: options.image ? [text, { type: "image" }] : [text],
    expectedOutputs: [text],
  };
  return {
    async available() {
      try {
        return (await model()?.availability(base)) === "available";
      } catch {
        return false;
      }
    },
    async ask({ prompt, system, schema, image }) {
      const api = model();
      if (!api) throw new Error("이 브라우저에는 기기 안의 AI 가 없습니다.");
      const session = await api.create(
        system ? { ...base, initialPrompts: [{ role: "system", content: system }] } : base,
      );
      try {
        const content: { type: string; value: unknown }[] = [{ type: "text", value: prompt }];
        if (image) content.push({ type: "image", value: image });
        return await session.prompt(
          [{ role: "user", content }],
          schema && { responseConstraint: schema },
        );
      } finally {
        session.destroy();
      }
    },
  };
}

/** expo-ai-kit 에서 쓰는 함수들. 앱이 패키지를 설치하고 `import * as kit from "expo-ai-kit"` 를 넘긴다. */
export interface ExpoAiKitLike {
  isAvailable(): Promise<boolean>;
  prepareBuiltInModel(): Promise<void>;
  sendMessage(
    messages: { role: "user"; content: string }[],
    options?: { systemPrompt?: string },
  ): Promise<{ text: string }>;
}

/**
 * 휴대폰에 든 AI — Apple Foundation Models(iOS) · Gemini Nano(Android). expo-ai-kit 을 거친다 (글만, Expo Go 에서는 안 된다).
 * 사진은 kit.recognizeText 로 글자를 읽어 prompt 에 넣거나 서버 모델에 맡긴다.
 */
export function expoOnDeviceAi(kit: ExpoAiKitLike): OnDeviceAi {
  return {
    async available() {
      try {
        return await kit.isAvailable();
      } catch {
        return false;
      }
    },
    async ask({ prompt, system, schema, image }) {
      if (image) throw new Error("expo-ai-kit 의 글 모델은 사진을 받지 않습니다.");
      await kit.prepareBuiltInModel();
      const content = schema
        ? `${prompt}\n\n다음 JSON 스키마에 맞는 JSON 만 답하라:\n${JSON.stringify(schema)}`
        : prompt;
      const { text } = await kit.sendMessage(
        [{ role: "user", content }],
        system ? { systemPrompt: system } : undefined,
      );
      return text;
    },
  };
}
