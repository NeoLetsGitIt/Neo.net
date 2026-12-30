/**
 * 네온 레인 입체 아이콘을 게임이 쓰는 이름과 크기로 바꿔 src/icons 에 넣는다 (ffmpeg 가 있어야 한다).
 * 아이콘의 이름은 게임의 이름이다: 재료와 단계("wheat2"), 섞는 요리("pancake"), 도구("sack").
 *
 *   node scripts/icons.mjs <아이콘을 푼 폴더>   # 그 아래 어디든 png/<이름>-256.png 이나 png/<이름>.png (256×256), animated/<이름>.webp
 */
import { execFileSync } from "node:child_process";
import { readdirSync, statSync } from "node:fs";
import { basename, join } from "node:path";
import { mixes } from "../src/mixes.ts";

/** 아이콘 이름이 게임의 이름과 다른 것. 단계마다 다른 그림이 없으면 같은 그림을 쓴다. 별은 화면이 붙인다. */
const renamed = {
  matchamochi: ["matcharicecake1"],
  kettle: ["barista1"],
  grinder: ["barista2"],
  espresso: ["barista3"],
  ...Object.fromEntries(
    ["sack", "basket", "fridge", "cooler", "blender"].map((tool) => [
      tool,
      [1, 2, 3].map((level) => tool + level),
    ]),
  ),
};
const chainNames = "wheat rice veg fruit egg milk meat fish coffee matcha sweet ice".split(" ");
/** 게임의 이름 ("wheat4", "pancake1", "coin"). 게임에 없는 아이콘은 넣지 않는다. */
const namesOf = (icon) =>
  renamed[icon] ??
  (chainNames.some((kind) => icon.startsWith(kind) && /^[1-6]$/.test(icon.slice(kind.length)))
    ? [icon]
    : icon in mixes
      ? [`${icon}1`]
      : icon === "coin"
        ? [icon]
        : []);

const source = process.argv[2];
if (!source) throw new Error("아이콘을 푼 폴더를 적어 주세요.");
const icons = join(import.meta.dirname, "../src/icons");
const run = (from, size, ...rest) =>
  execFileSync("ffmpeg", [
    "-v",
    "error",
    "-y",
    "-i",
    from,
    "-vf",
    `crop=iw*0.9:ih*0.9,scale=${size}:${size}:flags=lanczos`,
    ...rest,
  ]);

let total = 0;
for (const file of readdirSync(source, { recursive: true }).map((name) => join(source, name))) {
  const icon = basename(file).replace(/(-256)?\.png$|\.webp$/, "");
  const kind = file.endsWith(".png") ? "still" : "moving";
  if (icon === "coin" && kind === "moving") continue;
  for (const name of namesOf(icon)) convert(file, name, kind);
}
console.log(`모두 ${Math.round(total / 1024)} KB`);

function convert(file, name, kind) {
  const to = join(icons, kind === "moving" ? "moving" : "", `${name}.webp`);
  // 둘레의 빈 곳을 조금 잘라 낸다. 판에서는 폰의 40px(3배 화면이면 120px), PC 의 74px 로 보인다
  if (kind === "still") run(file, 160, "-c:v", "libwebp", "-quality", "86", to);
  else run(file, 160, "-c:v", "libwebp_anim", "-quality", "58", "-loop", "0", to);
  const { size } = statSync(to);
  total += size;
  console.log(kind, name, `${Math.round(size / 1024)} KB`);
}
