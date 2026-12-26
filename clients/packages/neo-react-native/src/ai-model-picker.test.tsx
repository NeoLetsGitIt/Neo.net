import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { AiModelPicker } from "./index";

afterEach(cleanup);

it("AiModelPicker shows the choices and picks one", () => {
  const pick = vi.fn();
  render(
    <AiModelPicker
      ai={{
        options: [
          { id: "device", title: "", kind: "device" },
          { id: "haiku", title: "Haiku", kind: "once" },
        ],
        selected: "device",
        pick,
        busy: false,
      }}
    />,
  );
  expect(screen.getByRole("button", { name: "기기 안에서 먼저 (무료)" })).toBeTruthy();
  fireEvent.click(screen.getByRole("button", { name: "Haiku (이번 한 번만)" }));
  expect(pick).toHaveBeenCalledWith("haiku");
});
