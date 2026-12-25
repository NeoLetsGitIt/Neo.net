/** 설치하는 웹앱(PWA): 서비스 워커 등록과 "앱으로 설치" 단추. 포장 앱 · 개발 서버에서는 하지 않는다. */
import { useSyncExternalStore } from "react";
import { isApp } from "./server";

interface InstallPrompt extends Event {
  prompt(): Promise<unknown>;
}

let prompt: InstallPrompt | null = null;
const listeners = new Set<() => void>();
const change = (next: InstallPrompt | null) => {
  prompt = next;
  for (const listener of listeners) listener();
};

export function setupInstall() {
  if (isApp || !import.meta.env.PROD) return;
  window.addEventListener("beforeinstallprompt", (e) => {
    e.preventDefault();
    change(e as InstallPrompt);
  });
  window.addEventListener("appinstalled", () => change(null));
  // 폰에서는 https 주소(또는 localhost)에서만 된다
  navigator.serviceWorker?.register(`${import.meta.env.BASE_URL}sw.js`).catch(() => {});
}

/** 설치할 수 있으면 설치 창을 띄우는 함수, 아니면 null. */
export function useInstall(): (() => void) | null {
  const ready = useSyncExternalStore(
    (listener) => {
      listeners.add(listener);
      return () => listeners.delete(listener);
    },
    () => prompt,
  );
  return ready
    ? () => {
        void ready.prompt();
        change(null);
      }
    : null;
}

/** 아이폰 · 아이패드는 설치 창이 없어 공유 메뉴로 넣어야 한다. */
export const needsIosHint =
  !isApp &&
  window.isSecureContext &&
  /iPhone|iPad/.test(navigator.userAgent) &&
  !window.matchMedia("(display-mode: standalone)").matches;
