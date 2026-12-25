// 에뮬레이터(또는 USB 로 이은 폰)에 깐 디버그 앱을 실제로 눌러 본다. CI(.github/workflows/board-apps.yml)가 부른다.
//   서버 주소 묻기 → config.json 저장 → 로비 → 앱이 만든 방에 웹(Chrome)이 들어와 한 판 시작 → 파일을 고치면 그 주소로 붙는지
// node smoke-android.mjs [서버 포트=5230] — adb 와 Chrome(CHROME) 이 필요하다. 화면은 shots/ 에 남는다
import { execFileSync, spawn } from "node:child_process";
import { mkdirSync, mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";

const port = process.argv[2] ?? "5230";
const app = "com.neoletsgitit.neoboard";
const file = `/sdcard/Android/data/${app}/files/config.json`;
const server = `http://10.0.2.2:${port}`; // 에뮬레이터에서 본 이 PC
const shots = join(import.meta.dirname, "shots");
mkdirSync(shots, { recursive: true });

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const adb = (...args) => execFileSync("adb", args, { encoding: "utf8" }).trim();
const shell = (...args) => adb("shell", ...args);
const shot = (name) =>
  writeFileSync(
    join(shots, `${name}.png`),
    execFileSync("adb", ["exec-out", "screencap", "-p"], { maxBuffer: 1 << 26 }),
  );

async function retry(what, action, seconds = 40) {
  let last;
  for (const end = Date.now() + seconds * 1000; Date.now() < end; await sleep(400)) {
    try {
      const value = await action();
      if (value) return value;
    } catch (e) {
      last = e;
    }
  }
  shot("failed");
  throw new Error(`${what} — 시간 초과 ${last ?? ""}`);
}

/** 디버그 포트로 페이지 하나를 다룬다. */
async function attach(devtools) {
  const page = await retry("페이지", async () => {
    const list = await (await fetch(`http://127.0.0.1:${devtools}/json`)).json();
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
  return {
    text: () => ev("document.body.innerText"),
    until: (e, seconds) => retry(e, () => ev(`!!(${e})`), seconds),
    click: (text) =>
      retry(`"${text}" 단추`, () =>
        ev(
          `(()=>{const b=[...document.querySelectorAll("button")].find(b=>!b.disabled&&b.textContent.includes(${JSON.stringify(text)}));b?.click();return !!b})()`,
        ),
      ),
    fill: (selector, value) =>
      ev(
        `(()=>{const i=document.querySelector(${JSON.stringify(selector)});Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,"value").set.call(i,${JSON.stringify(value)});i.dispatchEvent(new Event("input",{bubbles:true}))})()`,
      ),
    close: () => socket.close(),
  };
}

async function launch() {
  shell("am", "force-stop", app);
  shell("am", "start", "-W", "-n", `${app}/.MainActivity`);
  const pid = await retry("앱 실행", () => shell("pidof", app));
  adb("forward", "tcp:9333", `localabstract:webview_devtools_remote_${pid}`);
  return attach(9333);
}

const pass = (text) => console.log(`[PASS] ${text}`);

let page = await launch();
await page.until("document.querySelector(\"[aria-label='서버 주소']\")");
if (JSON.parse(shell("cat", file)).server !== "")
  throw new Error("처음 만든 config.json 이 이상합니다");
shot("1-server");
pass("처음 켜면 빈 config.json 을 만들고 서버 주소를 묻는다");

await page.fill("[aria-label='서버 주소']", `10.0.2.2:${port}`);
await page.click("연결");
await page.until("document.querySelector(\"[aria-label='아이디']\")");
if (JSON.parse(shell("cat", file)).server !== server)
  throw new Error("주소가 config.json 에 없습니다");
pass(`연결하면 config.json 에 저장한다: ${file}`);

const run = Date.now().toString(36).slice(-5);
await page.fill("[aria-label='아이디']", `${run}앱`);
await page.click("시작하기");
await page.until('document.querySelectorAll(".game-card").length === 10');
shot("2-lobby");
pass("로비에 게임 10종이 보인다");

await page.click("빙글 비행기");
await page.click("세션 만들기");
await page.until('document.querySelector(".waiting")');

const chrome = spawn(
  process.env.CHROME ?? "google-chrome",
  [
    "--headless=new",
    "--no-sandbox",
    "--remote-debugging-port=9334",
    `--user-data-dir=${mkdtempSync(join(tmpdir(), "neo-smoke-"))}`,
    `http://localhost:${port}/app/`,
  ],
  { stdio: "ignore" },
);
try {
  const web = await attach(9334);
  await web.until("document.querySelector(\"[aria-label='아이디']\")");
  await web.fill("[aria-label='아이디']", `${run}웹`);
  await web.click("시작하기");
  await web.until(`document.body.innerText.includes("방장 ${run}앱")`);
  await web.click("참여");
  await web.until('document.querySelector(".waiting")');
  shot("3-waiting");
  await page.click("게임 시작");
  await page.until('document.querySelector(".plane-board")');
  await web.until('document.querySelector(".plane-board")');
  await page.click("튕기기");
  shot("4-game");
  pass("앱이 만든 방에 웹이 들어와 함께 시작했다");
  web.close();
} finally {
  chrome.kill();
}

page.close();
const other = "http://10.0.2.2:1";
const edited = join(mkdtempSync(join(tmpdir(), "neo-smoke-")), "config.json");
writeFileSync(edited, JSON.stringify({ server: other }));
adb("push", edited, file);
page = await launch();
await page.until('document.body.innerText.includes("서버에 연결하지 못했습니다")', 60);
if (!(await page.text()).includes(other)) throw new Error("고친 주소를 쓰지 않았습니다");
shot("5-edited");
pass("기기의 config.json 을 고치면 그 주소로 붙는다");
page.close();
process.exit(0);
