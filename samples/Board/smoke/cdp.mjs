// 확인용: Chrome · 안드로이드 웹뷰를 디버그 포트로 다룬다.
import { spawn } from "node:child_process";
import { mkdtempSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

export const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

export async function retry(what, action, seconds = 40) {
  let last;
  for (const end = Date.now() + seconds * 1000; Date.now() < end; await sleep(300)) {
    try {
      const value = await action();
      if (value) return value;
    } catch (e) {
      last = e;
    }
  }
  throw new Error(`${what} — 시간 초과 ${last ?? ""}`);
}

export function openChrome(url, port) {
  return spawn(
    process.env.CHROME ??
      (process.platform === "win32"
        ? "C:/Program Files/Google/Chrome/Application/chrome.exe"
        : "google-chrome"),
    [
      "--headless=new",
      "--no-sandbox",
      "--no-first-run",
      `--remote-debugging-port=${port}`,
      `--user-data-dir=${mkdtempSync(join(tmpdir(), "neo-smoke-"))}`,
      url,
    ],
    { stdio: "ignore" },
  );
}

/** 디버그 포트의 페이지 하나. */
export async function attach(port) {
  const page = await retry("페이지", async () => {
    const list = await (await fetch(`http://127.0.0.1:${port}/json`)).json();
    return list.find((t) => t.type === "page" && t.url.startsWith("http"));
  });
  const socket = new WebSocket(page.webSocketDebuggerUrl);
  await new Promise((resolve, reject) => {
    socket.onopen = resolve;
    socket.onerror = reject;
  });
  const waiting = new Map();
  let id = 0;
  socket.onmessage = ({ data }) => {
    const message = JSON.parse(data);
    waiting.get(message.id)?.(message.result);
  };
  const ev = (expression) =>
    new Promise((resolve) => {
      waiting.set(++id, (r) => resolve(r?.result?.value));
      socket.send(
        JSON.stringify({
          id,
          method: "Runtime.evaluate",
          params: { expression, awaitPromise: true, returnByValue: true },
        }),
      );
    });
  /** 글이 들어 있는 단추를 누른다. 없으면 false. */
  const tryClick = (text) =>
    ev(
      `(()=>{const b=[...document.querySelectorAll("button")].find(b=>!b.disabled&&b.textContent.includes(${JSON.stringify(text)}));b?.dispatchEvent(new PointerEvent("pointerdown",{bubbles:true}));b?.click();return !!b})()`,
    );
  return {
    ev,
    tryClick,
    click: (text) => retry(`"${text}" 단추`, () => tryClick(text)),
    text: () => ev("document.body.innerText"),
    until: (e, seconds) => retry(e, () => ev(`!!(${e})`), seconds),
    fill: (selector, value) =>
      ev(
        `(()=>{const i=document.querySelector(${JSON.stringify(selector)});Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,"value").set.call(i,${JSON.stringify(value)});i.dispatchEvent(new Event("input",{bubbles:true}))})()`,
      ),
    close: () => socket.close(),
  };
}
