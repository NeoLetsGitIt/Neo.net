// 확인용 웹 사람: 정한 방장이 세션을 열면 들어가 서툴게 둔다 (비행기는 아무 때나 치고, 과일은 뒤집기만 한다).
// 다른 게임은 시작을 본 뒤 나가서 컴퓨터가 이어 두게 한다.
// node web-player.mjs <방장 아이디> [서버=http://localhost:5230] — 끝낼 때까지 돈다
import { attach, openChrome, sleep } from "./cdp.mjs";

const [host, server = "http://localhost:5230"] = process.argv.slice(2);
const port = 20_000 + Math.floor(Math.random() * 20_000);
const chrome = openChrome(`${server}/app/`, port);
process.on("exit", () => chrome.kill());
for (const signal of ["SIGINT", "SIGTERM"]) process.on(signal, () => process.exit(0));

const page = await attach(port);
await page.until("document.querySelector(\"[aria-label='아이디']\")");
await page.fill("[aria-label='아이디']", `웹${Date.now().toString(36).slice(-5)}`);
await page.click("시작하기");
console.log("web: 준비");

for (;;) {
  const where = await page.ev(`(()=>{
    if (document.querySelector(".ranking")) return "result";
    if (document.querySelector(".plane-spin")) return "plane";
    if (document.querySelector(".fruit-bell")) return "fruit";
    if (document.querySelector(".table")) return "other";
    if (document.querySelector(".waiting")) return "waiting";
    const row = [...document.querySelectorAll(".rooms li")].find(li => li.textContent.includes(${JSON.stringify(`방장 ${host} `)}));
    row?.querySelector("button")?.click();
    return row ? "join" : "lobby";
  })()`);
  if (where === "plane" && Math.random() < 0.3) await page.tryClick("튕기기");
  if (where === "fruit") await page.tryClick("카드 뒤집기");
  if (where === "other") {
    await sleep(2500);
    // 머리글의 나가기 → 정말 나갈지 묻는 창의 나가기 (맨 뒤 단추)
    for (let i = 0; i < 2; i++) {
      await page.ev(
        `[...document.querySelectorAll("button")].filter((b) => b.textContent.trim() === "나가기").at(-1)?.click()`,
      );
      await sleep(300);
    }
    console.log("web: 시작을 보고 나갔다");
    await sleep(1500);
  }
  if (where === "result") {
    console.log("web: 결과", (await page.text()).replace(/\s+/g, " ").slice(0, 200));
    await sleep(1500);
    await page.tryClick("나가기");
  }
  await sleep(where === "join" ? 1500 : 300);
}
