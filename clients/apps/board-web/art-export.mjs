// 그림 원본(src/art.ts) → 전용 앱이 읽는 art.json. 그림을 고쳤을 때 돌린다: node art-export.mjs
import { writeFileSync } from "node:fs";
import { join } from "node:path";
import { drawings, themes } from "./src/art.ts";

const file = join(import.meta.dirname, "../../../samples/Board/godot/art.json");
writeFileSync(file, `${JSON.stringify({ themes, drawings }, null, 1)}\n`);
console.log(`${file}: 그림 ${Object.keys(drawings).length}개`);

// 앱 아이콘 두 개도 같은 그림으로 만든다. PNG 는 이어서 node icons.mjs.
// 원형으로 잘려도 남게 가운데 66% 안에 그린다
const place = (id, x, y, size, turn = 0) => {
  const [left, top, width, height] = drawings[id].box.split(" ").map(Number);
  const scale = size / Math.max(width, height);
  return `    <g transform="translate(${x} ${y}) rotate(${turn}) scale(${scale}) translate(${-left - width / 2} ${-top - height / 2})">${drawings[id].body}</g>`;
};
const icon = (
  [top, bottom],
  front,
  radius = 0,
) => `<!-- 앱 아이콘 원본. node art-export.mjs 가 만든다 -->
<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 512 512" width="512" height="512" role="img" aria-label="네오 보드">
  <defs><linearGradient id="sky" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="${top}"/><stop offset="1" stop-color="${bottom}"/></linearGradient></defs>
  <rect id="back" width="512" height="512" rx="${radius}" fill="url(#sky)" />
  <g id="front">
${front.join("\n")}
  </g>
</svg>
`;
writeFileSync(
  join(import.meta.dirname, "icon.svg"),
  icon(
    ["#ff9ccb", "#9a6bf2"],
    [place("cat-happy", 240, 242, 320), place("die-5-white", 350, 356, 128, 12)],
  ),
);
writeFileSync(
  join(import.meta.dirname, "../../../samples/Board/godot/icon.svg"),
  icon(
    ["#5cc4ff", "#c5f0ff"],
    [place("cat-happy", 240, 300, 330), place("plane", 352, 128, 220, -10)],
    112,
  ),
);
