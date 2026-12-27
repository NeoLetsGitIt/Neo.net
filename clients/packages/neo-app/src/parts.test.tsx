import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, test, vi } from "vitest";
import { BeforeAfter, PhotoAlign, PhotoPins, ShotCamera, StepTimer } from "./index";

afterEach(() => {
  cleanup();
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

const photo = { url: "data:image/jpeg;base64,AA==", width: 300, height: 400 };

test("타이머는 0에서 멈추고 끝났다고 알린다", () => {
  vi.useFakeTimers();
  render(<StepTimer seconds={2} labels={{ pause: "멈춤", resume: "계속", over: "끝" }} />);
  expect(screen.getByRole("timer").textContent).toBe("0:02");
  act(() => vi.advanceTimersByTime(3000));
  expect(screen.getByRole("timer").textContent).toBe("0:00");
  expect(screen.getByText("끝")).toBeTruthy();
});

test("시간을 늘리면 남은 시간에 더하고, 다 된 뒤에도 다시 센다", () => {
  vi.useFakeTimers();
  const labels = { pause: "멈춤", resume: "계속", over: "끝", more: "더" };
  render(<StepTimer seconds={10} moreSeconds={30} labels={labels} />);
  act(() => vi.advanceTimersByTime(4000));
  fireEvent.click(screen.getByText("더"));
  expect(screen.getByRole("timer").textContent).toBe("0:36");
  act(() => vi.advanceTimersByTime(40_000));
  expect(screen.getByText("끝")).toBeTruthy();
  fireEvent.click(screen.getByText("더"));
  act(() => vi.advanceTimersByTime(5000));
  expect(screen.getByRole("timer").textContent).toBe("0:25");
});

test("핀을 누르면 그 항목을 알려 준다", () => {
  const pick = vi.fn();
  const pins = [
    { id: 7, x: 10, y: 10, label: "컵" },
    { id: 9, x: 200, y: 300, label: "접시", done: true },
  ];
  render(<PhotoPins photo={photo} alt="부엌" pins={pins} onPick={pick} />);
  fireEvent.click(screen.getByRole("button", { name: "2. 접시" }));
  expect(pick).toHaveBeenCalledWith(9);
});

test("비교 선을 움직이면 전 사진이 그만큼만 보인다", () => {
  const labels = { before: "전", after: "후", slider: "비교" };
  render(<BeforeAfter before="a" after="b" ratio={1} labels={labels} />);
  fireEvent.change(screen.getByLabelText("비교"), { target: { value: "30" } });
  expect(screen.getByAltText("전").style.clipPath).toContain("70%");
});

test("카메라를 못 열면 알린다", async () => {
  const denied = new Error("denied");
  vi.stubGlobal("navigator", { mediaDevices: { getUserMedia: () => Promise.reject(denied) } });
  const onError = vi.fn();
  const labels = { shoot: "찍기", cancel: "취소", ghost: "겹침" };
  const none = () => {};
  render(
    <ShotCamera ghost={photo} onShot={none} onCancel={none} onError={onError} labels={labels} />,
  );
  await vi.waitFor(() => expect(onError).toHaveBeenCalledWith(denied));
});

test("뒤로 가기는 지금 떠 있는 화면만 닫는다", async () => {
  const labels = { done: "완료", cancel: "취소", ghost: "겹침", zoom: "크기" };
  const show = (onCancel: () => void) =>
    render(
      <PhotoAlign
        ghost={photo}
        photo={photo}
        onDone={() => {}}
        onCancel={onCancel}
        labels={labels}
      />,
    );
  const overlay = () => vi.waitFor(() => expect(history.state?.neoOverlay).toBe(true));
  await vi.waitFor(() => expect(history.state).toBeNull());
  const push = vi.spyOn(history, "pushState");
  const first = vi.fn();
  const second = vi.fn();
  const { unmount } = show(first);
  await overlay();
  // 닫자마자 다른 화면이 떠도 앞 화면의 정리가 새 화면을 닫지 않는다
  unmount();
  show(second);
  await vi.waitFor(() => expect(push).toHaveBeenCalledTimes(2));
  await overlay();
  expect(second).not.toHaveBeenCalled();
  history.back();
  await vi.waitFor(() => expect(second).toHaveBeenCalledOnce());
  expect(first).not.toHaveBeenCalled();
});
