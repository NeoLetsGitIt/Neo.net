// 에뮬레이터(또는 USB 로 이은 폰)에 깐 디버그 앱을 실제로 눌러 본다. CI(.github/workflows/board-apps.yml)가 부른다.
//   서버 주소 묻기 → config.json 저장 → 로비 → 앱이 만든 방에 웹(Chrome)이 들어와 한 판 시작 → 파일을 고치면 그 주소로 붙는지
//   https:// 주소를 주면: 그 주소를 담은 앱을 위에 덮어 깐 뒤, 기기에 남은 옛 주소 대신 새 주소로 붙는지만 본다
// node smoke-android.mjs [서버 포트=5230 | https://서버] — adb 와 Chrome(CHROME) 이 필요하다. 화면은 shots/ 에 남는다
import { execFileSync } from "node:child_process";
import { mkdirSync, mkdtempSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { attach, openChrome, retry, sleep } from "../../../samples/Board/smoke/cdp.mjs";

const port = process.argv[2] ?? "5230";
const app = "com.neoletsgitit.neoboard";
const file = `/sdcard/Android/data/${app}/files/config.json`;
const server = `http://10.0.2.2:${port}`; // 에뮬레이터에서 본 이 PC
const shots = join(import.meta.dirname, "shots");
mkdirSync(shots, { recursive: true });

const adb = (...args) => execFileSync("adb", args, { encoding: "utf8" }).trim();
const shell = (...args) => adb("shell", ...args);
const shot = (name) =>
  writeFileSync(
    join(shots, `${name}.png`),
    execFileSync("adb", ["exec-out", "screencap", "-p"], { maxBuffer: 1 << 26 }),
  );

async function launch() {
  shell("am", "force-stop", app);
  shell("am", "start", "-W", "-n", `${app}/.MainActivity`);
  const pid = await retry("앱 실행", () => shell("pidof", app));
  adb("forward", "tcp:9333", `localabstract:webview_devtools_remote_${pid}`);
  return attach(9333);
}

process.on("uncaughtException", (e) => {
  console.error(e);
  shot("failed");
  console.error(
    adb(
      "logcat",
      "-d",
      "-t",
      "400",
      "chromium:V",
      "Capacitor:V",
      "Capacitor/Console:V",
      "AndroidRuntime:E",
      "*:S",
    ),
  );
  process.exit(1);
});

const pass = (text) => console.log(`[PASS] ${text}`);

// 느린 에뮬레이터에서 "Pixel Launcher isn't responding" 같은 시스템 창이 떠 뒤로 가기 키를 가로채지 않게 한다 (뜨기 전에 켠다)
shell("settings put global hide_error_dialogs 1");

if (port.startsWith("https://")) {
  const installed = await launch();
  await installed.until("document.querySelector(\"[aria-label='아이디']\")", 60);
  if (JSON.parse(shell("cat", file)).server !== "") throw new Error("옛 주소가 남아 있습니다");
  shot("6-built-in");
  pass(`덮어 깐 앱이 담긴 주소로 붙는다: ${port}`);
  installed.close();
  process.exit(0);
}

let page = await launch();
await page.until("document.querySelector(\"[aria-label='서버 주소']\")");
if (JSON.parse(shell("cat", file)).server !== "")
  throw new Error("처음 만든 config.json 이 이상합니다");
shot("1-server");
pass("처음 켜면 빈 config.json 을 만들고 서버 주소를 묻는다");

await page.fill("[aria-label='서버 주소']", `10.0.2.2:${port}`);
// 막 켜진 에뮬레이터는 네트워크가 늦게 붙는다 — 못 찾았다고 나오면 사람처럼 다시 누른다
const handle = "document.querySelector(\"[aria-label='아이디']\")";
for (let i = 0; i < 6 && !(await page.ev(`!!(${handle})`)); i++) {
  // 주소를 저장한 뒤에 끊기면 "서버에 연결하지 못했습니다" 화면이 나온다
  await page.click((await page.text()).includes("다시 시도") ? "다시 시도" : "연결");
  await page.until(
    `${handle} || document.querySelector("[role=alert]") || document.body.innerText.includes("다시 시도")`,
  );
  if (await page.ev(`!!(${handle})`)) break;
  console.log("서버를 찾지 못해 다시 누른다");
  await new Promise((done) => setTimeout(done, 5000));
}
await page.until(handle);
if (JSON.parse(shell("cat", file)).server !== server)
  throw new Error("주소가 config.json 에 없습니다");
pass(`연결하면 config.json 에 저장한다: ${file}`);

// 소셜 로그인: 폰의 브라우저가 앱 위에 열리고, neo-board:// 주소로 앱에 돌아온다 (제공자에서는 취소한 것으로)
const loginState =
  "Object.entries(localStorage).find(([k]) => k.startsWith('neo.board.login'))?.[1]";
// Chrome 의 첫 실행 안내가 늦게 떠 앱을 가리지 않게 한다
shell("echo 'chrome --disable-fre --no-first-run' > /data/local/tmp/chrome-command-line");
shell("am", "set-debug-app", "--persistent", "com.android.chrome");
const top = () => shell("dumpsys activity activities | grep topResumedActivity").split("\n").at(0);
/** 그 화면이 맨 앞에 나와 그대로 있을 때까지 (Chrome 은 화면을 몇 번 거쳐 연다). */
const front = (name) =>
  retry(`맨 앞 화면 ${name}`, async () => {
    for (let i = 0; i < 3; i++) {
      const now = top();
      if (!now?.includes(name)) throw new Error(now);
      await sleep(700);
    }
    return true;
  });
const main = `${app}/.MainActivity`;
/** 단추를 눌러 브라우저가 앞에 나온 뒤, 그 로그인의 state 를 준다. */
const leave = async () => {
  await page.click("Google");
  await front("CustomTabActivity");
  return page.ev(loginState);
};

const first = await leave();
shot("2-browser");
// 기기의 셸이 & 를 나누지 않게 따옴표로 감싼다
shell(
  "am start -W -a android.intent.action.VIEW -d 'neo-board://auth#error=x&error_description=forged&state=other'",
);
await front(main);
await page.until(`!(${loginState})`); // 한 번만 쓴다
if ((await page.text()).includes("forged")) throw new Error("남이 만든 주소를 받아들였습니다");

const second = await leave();
if (!first || !second || first === second) throw new Error("state 가 로그인마다 다르지 않습니다");
// 그 창이 이미 떠 있으면 뒤로 가기로는 안 닫힌다 — 홈 앱을 끝내 창을 없애고, 브라우저가 닫힐 때까지 누른다
await retry("브라우저 닫기", async () => {
  if (!top()?.includes("CustomTabActivity")) return true;
  shell("am", "force-stop", "com.google.android.apps.nexuslauncher");
  shell("input", "keyevent", "BACK");
  await sleep(1500);
});
await front(main);
// 제공자를 거치지 않고 끝 주소로 바로 간다 — 서버가 앱 주소로 넘겨주는 것을 브라우저가 따라와야 한다 (이용자의 터치 없이)
const callback = `${server}/account/mobile-callback?redirectUri=${encodeURIComponent("neo-board://auth")}&state=${second}&link=true`;
await page.ev(`Capacitor.nativePromise("Browser", "open", { url: ${JSON.stringify(callback)} })`);
await page.until(`!(${loginState})`);
// 서버는 브라우저의 언어로 알린다 (에뮬레이터는 영어)
await page.until(
  "/외부 로그인 정보를 가져오지 못했습니다|Could not read the external sign-in/.test(document.body.innerText)",
);
await front(main);
pass(
  "소셜 로그인: 브라우저를 열고, 서버가 넘겨주면 앱으로 돌아온다. 이 앱이 시작한 로그인만 받는다",
);

const run = Date.now().toString(36).slice(-5);
await page.fill("[aria-label='아이디']", `${run}앱`);
await page.click("시작하기");
await page.until('document.querySelectorAll(".game-card").length === 20');
shot("2-lobby");
pass("로비에 게임 20종이 보인다");

await page.click("빙글 비행기");
await page.click("세션 만들기");
await page.until('document.querySelector(".waiting")');

const chrome = openChrome(`http://localhost:${port}/app/`, 9334);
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
