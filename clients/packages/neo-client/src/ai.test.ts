import { afterEach, describe, expect, it, vi } from "vitest";
import { browserOnDeviceAi, expoOnDeviceAi, parseAiJson } from "./index";

afterEach(() => vi.unstubAllGlobals());

describe("parseAiJson", () => {
  it("reads JSON with text or code fences around it", () => {
    expect(parseAiJson('결과입니다.\n```json\n{"a":[1,2]}\n```')).toEqual({ a: [1, 2] });
    expect(parseAiJson("[1]")).toEqual([1]);
    expect(() => parseAiJson("모르겠어요")).toThrow(SyntaxError);
    expect(() => parseAiJson('{"a":')).toThrow(SyntaxError);
  });
});

describe("browserOnDeviceAi", () => {
  const ai = browserOnDeviceAi({ languages: ["ko"], image: true });

  it("is available only when the model is already on the device", async () => {
    expect(await ai.available()).toBe(false); // LanguageModel 이 없는 브라우저
    for (const [state, expected] of [
      ["available", true],
      ["downloadable", false],
      ["unavailable", false],
    ] as const) {
      const availability = vi.fn(async () => state);
      vi.stubGlobal("LanguageModel", { availability });
      expect(await ai.available()).toBe(expected);
      expect(availability).toHaveBeenCalledWith({
        expectedInputs: [{ type: "text", languages: ["ko"] }, { type: "image" }],
        expectedOutputs: [{ type: "text", languages: ["ko"] }],
      });
    }
    vi.stubGlobal("LanguageModel", { availability: () => Promise.reject(new Error("x")) });
    expect(await ai.available()).toBe(false);
  });

  it("sends the prompt, the picture and the schema and closes the session", async () => {
    const prompt = vi.fn(async () => "{}");
    const destroy = vi.fn();
    const create = vi.fn(async () => ({ prompt, destroy }));
    vi.stubGlobal("LanguageModel", { create });
    const image = new Blob(["x"]);
    await ai.ask({ prompt: "읽어라", system: "규칙", schema: { type: "object" }, image });
    expect(create).toHaveBeenCalledWith(
      expect.objectContaining({ initialPrompts: [{ role: "system", content: "규칙" }] }),
    );
    expect(prompt).toHaveBeenCalledWith(
      [
        {
          role: "user",
          content: [
            { type: "text", value: "읽어라" },
            { type: "image", value: image },
          ],
        },
      ],
      { responseConstraint: { type: "object" } },
    );
    prompt.mockRejectedValueOnce(new Error("실패"));
    await expect(ai.ask({ prompt: "x" })).rejects.toThrow("실패");
    expect(destroy).toHaveBeenCalledTimes(2);
  });
});

describe("expoOnDeviceAi", () => {
  it("prepares the built-in model and passes the system prompt and schema", async () => {
    const kit = {
      isAvailable: vi.fn(async () => true),
      prepareBuiltInModel: vi.fn(async () => {}),
      sendMessage: vi.fn(async (_messages: { content: string }[], _options?: object) => ({
        text: "답",
      })),
    };
    const ai = expoOnDeviceAi(kit);
    expect(await ai.available()).toBe(true);
    expect(await ai.ask({ prompt: "요약", system: "짧게", schema: { type: "array" } })).toBe("답");
    expect(kit.prepareBuiltInModel).toHaveBeenCalledOnce();
    const [messages, options] = kit.sendMessage.mock.calls[0] ?? [];
    expect(messages?.[0]?.content).toContain('{"type":"array"}');
    expect(options).toEqual({ systemPrompt: "짧게" });

    await expect(ai.ask({ prompt: "x", image: new Blob() })).rejects.toThrow();
    kit.isAvailable.mockRejectedValueOnce(new Error("Expo Go"));
    expect(await ai.available()).toBe(false);
  });
});
