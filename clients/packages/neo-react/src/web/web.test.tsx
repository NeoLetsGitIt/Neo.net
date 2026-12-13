import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { NeoI18nProvider } from "../i18n";
import { Alert, Field, LanguageSelect, Loading, Pager, TextInput } from "./index";

afterEach(cleanup);

describe("web components", () => {
  it("Field shows the label, the control and the server error", () => {
    render(
      <Field label="이름" error="이름을 입력하세요.">
        <TextInput invalid defaultValue="" />
      </Field>,
    );
    const input = screen.getByLabelText(/이름/);
    expect(input.getAttribute("aria-invalid")).toBe("true");
    expect(screen.getByText("이름을 입력하세요.")).toBeTruthy();
  });

  it("Alert renders nothing without a message and closes with a translated button", () => {
    const { container } = render(<Alert message={undefined} />);
    expect(container.innerHTML).toBe("");

    const dismiss = vi.fn();
    render(
      <NeoI18nProvider catalogs={{ ko: {}, en: {} }} locale="en" storageKey={null}>
        <Alert message="저장하지 못했습니다." onDismiss={dismiss} />
      </NeoI18nProvider>,
    );
    expect(screen.getByRole("alert").textContent).toContain("저장하지 못했습니다.");
    fireEvent.click(screen.getByRole("button", { name: "Close" }));
    expect(dismiss).toHaveBeenCalledOnce();
  });

  it("Loading uses the framework text by default", () => {
    render(<Loading />);
    expect(screen.getByRole("status").textContent).toBe("불러오는 중...");
  });

  it("Pager hides for one page and moves between pages", () => {
    const { container } = render(<Pager page={1} totalPages={1} onPageChange={() => {}} />);
    expect(container.innerHTML).toBe("");

    const onPageChange = vi.fn();
    render(<Pager page={1} totalPages={8} onPageChange={onPageChange} />);
    expect((screen.getByRole("button", { name: "이전" }) as HTMLButtonElement).disabled).toBe(true);
    expect(screen.getByRole("button", { name: "1" }).getAttribute("aria-current")).toBe("page");
    expect(screen.queryByRole("button", { name: "6" })).toBeNull();

    fireEvent.click(screen.getByRole("button", { name: "다음" }));
    fireEvent.click(screen.getByRole("button", { name: "3" }));
    fireEvent.click(screen.getByRole("button", { name: "1" })); // 현재 쪽은 무시
    expect(onPageChange.mock.calls).toEqual([[2], [3]]);
  });

  it("LanguageSelect lists catalog languages and switches", () => {
    render(
      <NeoI18nProvider catalogs={{ ko: {}, en: {} }} preferred={["ko"]} storageKey={null}>
        <LanguageSelect />
      </NeoI18nProvider>,
    );
    const select = screen.getByLabelText("언어") as HTMLSelectElement;
    expect([...select.options].map((o) => o.value)).toEqual(["ko", "en"]);
    fireEvent.change(select, { target: { value: "en" } });
    expect((screen.getByLabelText("Language") as HTMLSelectElement).value).toBe("en");
  });
});
