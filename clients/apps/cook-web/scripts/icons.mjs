/**
 * 네온 레인 입체 아이콘을 게임이 쓰는 이름과 크기로 바꿔 src/icons 에 넣는다 (ffmpeg 가 있어야 한다).
 * 새 아이콘이 오면 `names` 에 한 줄 더하고, drawings.tsx 에서 그 그림을 지운다.
 *
 *   node scripts/icons.mjs <아이콘을 푼 폴더>   # 그 아래 어디든 png/<이름>-256.png 이나 png/<이름>.png (256×256), animated/<이름>.webp
 */
import { execFileSync } from "node:child_process";
import { readdirSync, statSync } from "node:fs";
import { basename, join } from "node:path";

/** 아이콘 이름 → 게임의 이름 (game.ts 의 재료와 단계, mixes.ts 의 요리 + 1). */
const names = {
  flour: "wheat2",
  bread: "wheat4",
  pizza: "wheat6",
  strawberry: "fruit1",
  egg: "egg1",
  milk: "milk1",
  cheese: "milk3",
  cake: "milk6",
  meat: "meat1",
  fish: "fish1",
  burger: "burger1",
  coin: "coin",
  // 카페
  ...Object.fromEntries(
    ["coffee", "matcha", "sweet", "ice"].flatMap((kind) =>
      [1, 2, 3, 4, 5, 6].map((level) => [kind + level, kind + level]),
    ),
  ),
  milk2: "milk2",
  waffle: "waffle1",
  donut: "donut1",
  latte: "latte1",
  mocha: "mocha1",
  macchiato: "macchiato1",
  tiramisu: "tiramisu1",
  matchabingsu: "matchabingsu1",
  matchamochi: "matcharicecake1",
  honeybread: "honeybread1",
  smoothie: "smoothie1",
  bubbletea: "bubbletea1",
  croissant: "croissant1",
  macaron: "macaron1",
  cupcake: "cupcake1",
  kettle: "barista1",
  grinder: "barista2",
  espresso: "barista3",
  // 단계마다 다른 그림이 없으면 같은 그림을 쓴다. 별은 화면이 붙인다
  blender: ["blender1", "blender2", "blender3"],
};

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
  if (!names[icon] || (icon === "coin" && kind === "moving")) continue;
  for (const name of [names[icon]].flat()) convert(file, name, kind);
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
