/**
 * 네온 레인 입체 아이콘을 게임이 쓰는 이름과 크기로 바꿔 src/icons 에 넣는다 (ffmpeg 가 있어야 한다).
 * 아이콘의 이름은 게임의 이름이다: 재료와 단계("wheat2"), 섞는 요리("pancake"), 도구("sack").
 *
 *   node scripts/icons.mjs <아이콘을 푼 폴더>   # 그 아래 어디든 png/<이름>-256.png 이나 png/<이름>.png (256×256), animated/<이름>.webp
 */
import { execFileSync } from "node:child_process";
import { readdirSync, statSync } from "node:fs";
import { basename, join } from "node:path";
import { readSettings } from "@neo/settings";

const { chains: chainNames, mixes } = readSettings(join(import.meta.dirname, "../rules.json"));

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
/** 가장자리까지 차는 그림. 둘레를 덜 잘라야 손잡이나 김이 잘리지 않는다. 멈춘 것과 움직이는 것이 같아야 한다. */
const full = new Set(
  (
    "cooler coffee2 latte macchiato honeybread ricecake matchamochi matcha6 milk5 egg4 veg5 fruit6 rice6 " +
    "macaron cheesecake cupcake dumpling sashimi tiramisu eggtart"
  ).split(" "),
);
const iconOf = (file) => basename(file).replace(/(-256)?\.png$|\.webp$/, "");
const run = (from, size, ...rest) => {
  const cut = full.has(iconOf(from)) ? 0.97 : 0.9;
  execFileSync("ffmpeg", [
    "-v",
    "error",
    "-y",
    "-i",
    from,
    "-vf",
    `crop=iw*${cut}:ih*${cut},scale=${size}:${size}:flags=lanczos`,
    ...rest,
  ]);
};

let total = 0;
for (const file of readdirSync(source, { recursive: true }).map((name) => join(source, name))) {
  const icon = iconOf(file);
  const kind = file.endsWith(".png") ? "still" : "moving";
  for (const name of namesOf(icon)) {
    // 움직이는 것은 요리만 쓴다 (주문과 새 요리 창). 재료의 1~3단계와 도구, 코인은 멈춘 그림뿐이다
    if (kind === "still" || /[4-6]$/.test(name) || name.slice(0, -1) in mixes)
      convert(file, name, kind);
  }
}
console.log(`모두 ${Math.round(total / 1024)} KB`);

function convert(file, name, kind) {
  const to = join(icons, kind === "moving" ? "moving" : "", `${name}.webp`);
  // 둘레의 빈 곳을 조금 잘라 낸다. 판에서는 폰의 40px(3배 화면이면 120px), PC 의 74px 로 보인다
  if (kind === "still") run(file, 160, "-c:v", "libwebp", "-quality", "86", to);
  else run(file, 160, "-c:v", "libwebp_anim", "-quality", "50", "-loop", "0", to);
  const { size } = statSync(to);
  total += size;
  console.log(kind, name, `${Math.round(size / 1024)} KB`);
}
