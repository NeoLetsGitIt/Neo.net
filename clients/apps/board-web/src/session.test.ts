import { expect, test, vi } from "vitest";

// iOS 앱을 처음 켰을 때: 화면의 출처가 http 가 아니고(capacitor://localhost), 저장한 서버 주소도 없다
vi.stubGlobal("window", {
  location: { origin: "capacitor://localhost", search: "" },
  localStorage: { getItem: () => null, setItem: () => {}, removeItem: () => {} },
  Capacitor: {
    isNativePlatform: () => true,
    getPlatform: () => "ios",
    nativePromise: () => Promise.reject(new Error("파일 없음")),
  },
});
vi.stubGlobal("fetch", async () => new Response('{ "server": "" }'));

test("주소가 없는 iOS 앱도 켜진다", async () => {
  const { serverUrl } = await import("./server");
  expect(serverUrl).toBeNull();
  await expect(import("./session")).resolves.toHaveProperty("start");
});
