// icon.svg → 웹 · 앱 아이콘 PNG. 아이콘을 고쳤을 때만 손으로 돌린다: node icons.mjs (Chrome 필요, 다른 곳에 있으면 CHROME)
import { execFileSync } from "node:child_process";
import { existsSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { dirname, join } from "node:path";
import { pathToFileURL } from "node:url";

const chrome = process.env.CHROME ?? "C:/Program Files/Google/Chrome/Application/chrome.exe";
const here = import.meta.dirname;
const svg = readFileSync(join(here, "icon.svg"), "utf8");
const back = /<rect id="back"[^>]*>/;
const temp = mkdtempSync(join(tmpdir(), "neo-icons-"));

/** radius: 모서리 (%), front: 배경 없이 그림만 (적응형 아이콘의 앞판) */
function draw(file, size, { radius = 0, front = false, splash = false } = {}) {
  const out = join(here, file);
  if (!existsSync(dirname(out))) mkdirSync(dirname(out), { recursive: true });
  // 적응형 앞판은 108dp 중 가운데 72dp 만 보인다
  const viewBox = splash ? "-1110 -1110 2732 2732" : front ? "-128 -128 768 768" : "0 0 512 512";
  const image = (front || splash ? svg.replace(back, "") : svg).replace(
    'viewBox="0 0 512 512"',
    `viewBox="${viewBox}"`,
  );
  const page = join(temp, "icon.html");
  writeFileSync(
    page,
    `<style>*{margin:0}body{background:${splash ? "#173f35" : "transparent"};overflow:hidden}svg{display:block;width:${size}px;height:${size}px;border-radius:${radius}%}</style>${image}`,
  );
  execFileSync(
    chrome,
    [
      "--headless=new",
      `--user-data-dir=${join(temp, "profile")}`,
      "--force-device-scale-factor=1",
      "--default-background-color=00000000",
      // 창이 너무 작으면 Chrome 이 키운다 — 그래서 작은 것은 배율로 줄이지 않고 화면만 자른다
      `--window-size=${size},${size}`,
      `--screenshot=${out}`,
      pathToFileURL(page).href,
    ],
    { stdio: "ignore" },
  );
  console.log(file);
}

draw("public/icon-192.png", 192, { radius: 22 });
draw("public/icon-512.png", 512, { radius: 22 });
draw("public/icon-maskable-512.png", 512);
draw("public/apple-touch-icon.png", 180);

const app = "../board-app";
if (existsSync(join(here, app, "android"))) {
  const res = `${app}/android/app/src/main/res`;
  for (const [name, dp] of Object.entries({
    mdpi: 1,
    hdpi: 1.5,
    xhdpi: 2,
    xxhdpi: 3,
    xxxhdpi: 4,
  })) {
    draw(`${res}/mipmap-${name}/ic_launcher.png`, 48 * dp, { radius: 22 });
    draw(`${res}/mipmap-${name}/ic_launcher_round.png`, 48 * dp, { radius: 50 });
    draw(`${res}/mipmap-${name}/ic_launcher_foreground.png`, 108 * dp, { front: true });
  }
}
if (existsSync(join(here, app, "ios"))) {
  draw(`${app}/ios/App/App/Assets.xcassets/AppIcon.appiconset/AppIcon-512@2x.png`, 1024);
  draw(`${app}/ios/App/App/Assets.xcassets/Splash.imageset/splash.png`, 1366, { splash: true });
}
rmSync(temp, { recursive: true, force: true, maxRetries: 5, retryDelay: 300 });
