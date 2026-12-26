import type { AiSettings, OnDeviceAi } from "@neo/client";
import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { type AiRun, type AiRunOptions, useAiRun } from "../ai";
import { AiModelSelect } from "./index";

afterEach(cleanup);

const settings: AiSettings = {
  model: "haiku",
  onDevice: true,
  models: [
    { name: "haiku", title: "Haiku" },
    { name: "sonnet", title: "Sonnet" },
  ],
};
const phone = (available = true): OnDeviceAi => ({
  available: async () => available,
  ask: async () => "기기",
});

let ai: AiRun<string, string>;
function Screen(props: AiRunOptions<string, string>) {
  ai = useAiRun(props);
  return <AiModelSelect ai={ai} />;
}
const select = () => screen.getByLabelText("AI 모델") as HTMLSelectElement;
const labels = () => [...select().options].map((o) => o.text);
const run = async (input = "글") => {
  let result: string | undefined;
  await act(async () => {
    result = await ai.run(input);
  });
  return result;
};

describe("useAiRun + AiModelSelect", () => {
  it("uses the default model and the picked model only once", async () => {
    const server = vi.fn(async (_: string, model?: string) => model ?? "기본");
    render(<Screen settings={settings} server={server} />);
    expect(labels()).toEqual(["Haiku (기본)", "Sonnet (이번 한 번만)"]);
    expect(await run()).toBe("기본");
    expect(ai.used).toBe("haiku");

    fireEvent.change(select(), { target: { value: "sonnet" } });
    expect(select().value).toBe("sonnet");
    expect(await run()).toBe("sonnet");
    expect(ai.used).toBe("sonnet");
    expect(select().value).toBe("haiku");
    expect(await run()).toBe("기본");
    expect(server.mock.calls.map((c) => c[1])).toEqual([undefined, "sonnet", undefined]);
  });

  it("goes back to the default after a failure and refuses a second run meanwhile", async () => {
    let fail = (_: Error) => {};
    const server = vi.fn(
      () =>
        new Promise<string>((_, reject) => {
          fail = reject;
        }),
    );
    render(<Screen settings={settings} server={server} />);
    fireEvent.change(select(), { target: { value: "sonnet" } });
    let first: Promise<unknown> = Promise.resolve();
    act(() => {
      first = ai.run("글").catch((e) => e.message);
    });
    expect(select().disabled).toBe(true);
    await expect(ai.run("글")).rejects.toThrow("이미");
    await act(async () => fail(new Error("한도")));
    expect(await first).toBe("한도");
    expect(server).toHaveBeenCalledOnce();
    expect(select().value).toBe("haiku");
    expect(select().disabled).toBe(false);
  });

  it("starts on the device and falls back to the cheap server model", async () => {
    const server = vi.fn(async (_: string, model?: string) => model ?? "기본");
    const device = { ai: phone(), run: vi.fn(async () => "기기") };
    render(<Screen settings={settings} server={server} device={device} />);
    await waitFor(() =>
      expect(labels()).toEqual([
        "기기 안에서 먼저 (무료)",
        "Haiku (이번 한 번만)",
        "Sonnet (이번 한 번만)",
      ]),
    );
    expect(await run()).toBe("기기");
    expect(ai.used).toBe("device");
    expect(server).not.toHaveBeenCalled();

    device.run.mockRejectedValueOnce(new Error("JSON 아님"));
    expect(await run()).toBe("기본");
    expect(ai.used).toBe("haiku");

    fireEvent.change(select(), { target: { value: "sonnet" } });
    expect(await run()).toBe("sonnet");
    expect(select().value).toBe("device");
    expect(device.run).toHaveBeenCalledTimes(2);
  });

  it("ignores the device when it is missing or turned off in the settings", async () => {
    const server = vi.fn(async () => "서버");
    const device = { ai: phone(false), run: vi.fn(async () => "기기") };
    const { rerender } = render(<Screen settings={settings} server={server} device={device} />);
    expect(await run()).toBe("서버");
    rerender(
      <Screen
        settings={{ ...settings, onDevice: false }}
        server={server}
        device={{ ...device, ai: phone() }}
      />,
    );
    expect(await run()).toBe("서버");
    expect(device.run).not.toHaveBeenCalled();
  });

  it("never leaves the device without a server function", async () => {
    const device = { ai: phone(), run: vi.fn(async () => "기기") };
    render(<Screen settings={settings} device={device} />);
    await waitFor(() => expect(ai.selected).toBe("device"));
    expect(screen.queryByLabelText("AI 모델")).toBeNull();
    device.run.mockRejectedValueOnce(new Error("실패"));
    await act(async () => {
      await expect(ai.run("글")).rejects.toThrow("실패");
    });
    cleanup();
    render(<Screen settings={settings} device={{ ...device, ai: phone(false) }} />);
    await act(async () => {
      await expect(ai.run("글")).rejects.toThrow("쓸 수 없습니다");
    });
  });
});
