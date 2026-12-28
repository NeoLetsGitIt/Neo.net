/**
 * 그림 원본. 웹은 그대로 쓰고, 전용 앱(samples/Board/godot)은 `node art-export.mjs` 가 만든 art.json 을 읽는다.
 * Godot 의 SVG 는 글자 · 필터를 그리지 못하므로 도형만 쓴다. 숫자는 화면마다 글자로 얹는다.
 * `{c}` `{l}` `{d}` 는 쓰는 쪽이 넣는 색과 그 밝은 · 어두운 색 (자리 색 등).
 */
import { tiles } from "./games/castleTiles.ts";

export interface Drawing {
  box: string;
  body: string;
}

export type Mood = "idle" | "happy" | "sad" | "sleep";
export const moods: Mood[] = ["idle", "happy", "sad", "sleep"];

const ink = "#4a3350";
const art: Record<string, Drawing> = {};
let made = 0;

/** 위에서 아래로 밝아지는 색. 그림마다 다른 이름을 붙인다. */
function shade(top: string, bottom: string): [defs: string, fill: string] {
  const id = `g${++made}`;
  return [
    `<defs><linearGradient id="${id}" x1="0" y1="0" x2="0" y2="1"><stop offset="0" stop-color="${top}"/><stop offset="1" stop-color="${bottom}"/></linearGradient></defs>`,
    `url(#${id})`,
  ];
}

/** 모두가 나누어 쓰는 얼굴: 큰 눈, 볼, 작은 입. */
export function face(
  x: number,
  y: number,
  s: number,
  mood: Mood | "wow" | "beak" = "idle",
  color = ink,
) {
  const line = `fill="none" stroke="${color}" stroke-width="2.4" stroke-linecap="round" stroke-linejoin="round"`;
  const blush = `<ellipse cx="-16" cy="6" rx="4.6" ry="3" fill="#ff7f9c" fill-opacity="0.6"/><ellipse cx="16" cy="6" rx="4.6" ry="3" fill="#ff7f9c" fill-opacity="0.6"/>`;
  const eye = (at: number, r: number) =>
    `<ellipse cx="${at}" cy="0" rx="${r}" ry="${r * 1.2}" fill="${color}"/><circle cx="${at + r * 0.3}" cy="${-r * 0.45}" r="${r * 0.38}" fill="#ffffff"/>`;
  const parts = {
    beak: `${eye(-9, 3.8)}${eye(9, 3.8)}`,
    idle: `${eye(-9, 3.8)}${eye(9, 3.8)}<path d="M-4 6 Q-2 9 0 6 Q2 9 4 6" ${line}/>`,
    wow: `${eye(-9, 4.6)}${eye(9, 4.6)}<ellipse cx="0" cy="9" rx="3" ry="3.8" fill="${color}"/>`,
    happy: `<path d="M-13 1 Q-9 -6 -5 1 M5 1 Q9 -6 13 1" ${line}/><path d="M-6 5 H6 Q5 14 0 14 Q-5 14 -6 5 Z" fill="#c23b52"/><path d="M-3 12 Q0 9 3 12 Q0 15 -3 12 Z" fill="#ff9db0"/>`,
    sad: `${eye(-9, 3.4)}${eye(9, 3.4)}<path d="M-14 -7 L-7 -9 M14 -7 L7 -9 M-4 11 Q0 6 4 11" ${line}/><path d="M13 6 Q17 12 13 14 Q9 12 13 6 Z" fill="#6cc3f2"/>`,
    sleep: `<path d="M-13 0 Q-9 5 -5 0 M5 0 Q9 5 13 0" ${line}/><ellipse cx="0" cy="9" rx="2.2" ry="1.8" fill="${color}"/>`,
  };
  return `<g transform="translate(${x} ${y}) scale(${s})">${blush}${parts[mood]}</g>`;
}

// ───────── 자리마다 하나씩: 동물 친구 열 ─────────

/** 자리 색(ui.tsx 의 seatColors)과 같은 순서. */
export const animals = [
  "cat",
  "penguin",
  "chick",
  "frog",
  "rabbit",
  "fox",
  "koala",
  "pig",
  "bear",
  "panda",
] as const;

/** 머리 하나: 몸 색, 귀(머리 뒤), 무늬(머리 위 · 얼굴 아래), 얼굴 높이. */
const heads: Record<(typeof animals)[number], [string, string, string, string, number]> = {
  cat: [
    "#ffd9a0",
    "#f7b563",
    `<path d="M22 44 L20 12 Q21 8 25 11 L46 26 Z M78 44 L80 12 Q79 8 75 11 L54 26 Z" fill="#f7b563"/><path d="M26 32 L25 18 L37 27 Z M74 32 L75 18 L63 27 Z" fill="#ff9db0"/>`,
    `<path d="M50 23 v9 M41 25 l2 7 M59 25 l-2 7" stroke="#d98a35" stroke-width="4" stroke-linecap="round"/><path d="M12 58 h10 M13 67 l9 -3 M88 58 h-10 M87 67 l-9 -3" stroke="#d98a35" stroke-width="2" stroke-linecap="round"/>`,
    56,
  ],
  penguin: [
    "#5b7fd6",
    "#38539c",
    `<path d="M46 20 q-4 -12 6 -14 q-3 6 2 8 q6 -3 8 1 q-6 1 -9 6 z" fill="#38539c"/>`,
    `<path d="M50 40 C40 26 20 34 21 56 C22 78 38 84 50 84 C62 84 78 78 79 56 C80 34 60 26 50 40 Z" fill="#ffffff"/><path d="M43 62 Q50 58 57 62 Q50 72 43 62 Z" fill="#ffb02e"/>`,
    53,
  ],
  chick: [
    "#ffe97a",
    "#ffc933",
    `<path d="M50 22 q-10 -14 -2 -17 q1 6 4 7 q4 -8 9 -4 q-6 5 -5 14 z" fill="#ff9f2e"/>`,
    `<path d="M42 62 Q50 55 58 62 Q50 71 42 62 Z" fill="#ff8a3d"/>`,
    53,
  ],
  frog: [
    "#a5e06c",
    "#63b944",
    `<circle cx="29" cy="27" r="14" fill="#7fce53"/><circle cx="71" cy="27" r="14" fill="#7fce53"/><circle cx="29" cy="26" r="8" fill="#ffffff"/><circle cx="71" cy="26" r="8" fill="#ffffff"/><circle cx="30" cy="27" r="4.6" fill="${ink}"/><circle cx="70" cy="27" r="4.6" fill="${ink}"/>`,
    `<ellipse cx="50" cy="72" rx="24" ry="11" fill="#dcf7b8"/>`,
    60,
  ],
  rabbit: [
    "#ffffff",
    "#e3d8f5",
    `<ellipse cx="35" cy="20" rx="9" ry="20" fill="#efe7fb" transform="rotate(-9 35 20)"/><ellipse cx="65" cy="20" rx="9" ry="20" fill="#efe7fb" transform="rotate(9 65 20)"/><ellipse cx="35" cy="22" rx="4.5" ry="14" fill="#ffb5c8" transform="rotate(-9 35 22)"/><ellipse cx="65" cy="22" rx="4.5" ry="14" fill="#ffb5c8" transform="rotate(9 65 22)"/>`,
    "",
    57,
  ],
  fox: [
    "#ffa95c",
    "#f07a2c",
    `<path d="M20 46 L15 12 Q16 7 21 11 L46 27 Z M80 46 L85 12 Q84 7 79 11 L54 27 Z" fill="#f07a2c"/><path d="M23 32 L20 17 L34 27 Z M77 32 L80 17 L66 27 Z" fill="#5b3a4a"/>`,
    `<path d="M17 58 Q34 54 50 70 Q66 54 83 58 Q80 84 50 85 Q20 84 17 58 Z" fill="#fff6ea"/>`,
    54,
  ],
  koala: [
    "#c9d3df",
    "#9aa9bd",
    `<circle cx="19" cy="34" r="17" fill="#a9b7c9"/><circle cx="81" cy="34" r="17" fill="#a9b7c9"/><circle cx="19" cy="35" r="10" fill="#ffd3de"/><circle cx="81" cy="35" r="10" fill="#ffd3de"/>`,
    `<ellipse cx="50" cy="58" rx="7" ry="9" fill="#5b6478"/><ellipse cx="48" cy="54" rx="2" ry="3" fill="#ffffff" fill-opacity="0.5"/>`,
    53,
  ],
  pig: [
    "#ffc7d6",
    "#ff97b3",
    `<path d="M22 40 L20 15 Q34 14 44 27 Z M78 40 L80 15 Q66 14 56 27 Z" fill="#ff86a6"/>`,
    `<ellipse cx="50" cy="62" rx="13" ry="9" fill="#ff86a6"/><ellipse cx="45" cy="62" rx="2.4" ry="3.6" fill="#b8476a"/><ellipse cx="55" cy="62" rx="2.4" ry="3.6" fill="#b8476a"/>`,
    51,
  ],
  bear: [
    "#d9a273",
    "#b27343",
    `<circle cx="24" cy="28" r="13" fill="#b27343"/><circle cx="76" cy="28" r="13" fill="#b27343"/><circle cx="24" cy="29" r="7" fill="#f5cfa6"/><circle cx="76" cy="29" r="7" fill="#f5cfa6"/>`,
    `<ellipse cx="50" cy="67" rx="16" ry="12" fill="#f8e0c2"/><ellipse cx="50" cy="61" rx="5" ry="3.6" fill="${ink}"/>`,
    53,
  ],
  panda: [
    "#ffffff",
    "#e4e8f0",
    `<circle cx="23" cy="27" r="13" fill="#454257"/><circle cx="77" cy="27" r="13" fill="#454257"/>`,
    `<ellipse cx="33" cy="56" rx="11" ry="13" fill="#6b6785" transform="rotate(24 33 56)"/><ellipse cx="67" cy="56" rx="11" ry="13" fill="#6b6785" transform="rotate(-24 67 56)"/>`,
    56,
  ],
};

/** 부리 · 코가 입을 대신하는 동물. */
const snouts: string[] = ["penguin", "chick", "pig", "koala"];

for (const name of animals) {
  const [top, bottom, ears, marks, y] = heads[name];
  for (const mood of moods) {
    const [defs, fill] = shade(top, bottom);
    // 입이 부리 · 코에 가려지는 동물은 얼굴을 조금 넓게 그린다
    art[`${name}-${mood}`] = {
      box: "0 0 100 100",
      body: `${defs}${ears}<ellipse cx="50" cy="56" rx="38" ry="33" fill="${fill}"/>${marks}<ellipse cx="36" cy="33" rx="9" ry="4" fill="#ffffff" fill-opacity="0.45" transform="rotate(-18 36 33)"/>${
        name === "panda"
          ? face(
              50,
              y,
              1.45,
              mood,
              mood === "idle" || mood === "sad" ? "#2c2940" : "#ffffff",
            ).replace(/(<path d="M-4 (6|11)[^>]*stroke=")#2c2940/, "$1#2c2940")
          : face(50, y, 1.45, mood === "idle" && snouts.includes(name) ? "beak" : mood)
      }${mood === "sleep" ? `<path d="M80 22 h9 l-9 10 h9 M91 6 h6 l-6 7 h6" fill="none" stroke="#ffffff" stroke-width="3" stroke-linecap="round" stroke-linejoin="round"/>` : ""}`,
    };
  }
}

// ───────── 공통 소품 ─────────

const [coinDefs, coinFill] = shade("#ffe588", "#ffb92e");
art.coin = {
  box: "0 0 48 48",
  body: `${coinDefs}<circle cx="24" cy="26" r="20" fill="#d98a13"/><circle cx="24" cy="23" r="20" fill="${coinFill}"/><circle cx="24" cy="23" r="15" fill="none" stroke="#f39c1f" stroke-width="2.5"/>${face(24, 23, 0.72, "idle", "#9a5b0c")}<path d="M10 17 Q14 9 22 7" fill="none" stroke="#ffffff" stroke-width="3" stroke-linecap="round" stroke-opacity="0.8"/>`,
};
const [crownDefs, crownFill] = shade("#ffe588", "#ffae2b");
art.crown = {
  box: "0 0 60 44",
  body: `${crownDefs}<path d="M6 38 L3 13 Q4 9 8 12 L19 21 L27 5 Q30 1 33 5 L41 21 L52 12 Q56 9 57 13 L54 38 Q30 44 6 38 Z" fill="${crownFill}" stroke="#d98a13" stroke-width="2.5" stroke-linejoin="round"/><circle cx="30" cy="28" r="4.5" fill="#ff5d7d"/><circle cx="16" cy="30" r="3" fill="#59c2ff"/><circle cx="44" cy="30" r="3" fill="#59c2ff"/>`,
};
const [starDefs, starFill] = shade("#fff09a", "#ffbf2e");
const starPath =
  "M50 8 Q54 8 56 13 L64 32 L85 34 Q93 36 87 43 L71 57 L76 78 Q77 87 69 83 L50 71 L31 83 Q23 87 24 78 L29 57 L13 43 Q7 36 15 34 L36 32 L44 13 Q46 8 50 8 Z";
art.star = {
  box: "0 0 100 92",
  body: `${starDefs}<path d="${starPath}" fill="${starFill}" stroke="#f0931f" stroke-width="3"/>${face(50, 48, 1.1, "happy")}`,
};
art.cloud = {
  box: "0 0 160 80",
  body: `<path d="M30 70 a22 22 0 0 1 2 -44 a30 30 0 0 1 56 -8 a24 24 0 0 1 36 16 a19 19 0 0 1 4 36 z" fill="#ffffff" fill-opacity="0.9"/>`,
};
const [heartDefs, heartFill] = shade("#ff8fa6", "#f2385a");
const heartPath = "M20 36 C-4 19 5 2 20 11 C35 2 44 19 20 36 Z";
art.heart = {
  box: "0 0 40 40",
  body: `${heartDefs}<path d="${heartPath}" fill="${heartFill}"/><ellipse cx="12" cy="13" rx="4" ry="2.5" fill="#ffffff" fill-opacity="0.7" transform="rotate(-35 12 13)"/>`,
};
art["heart-empty"] = {
  box: "0 0 40 40",
  body: `<path d="${heartPath}" fill="#eadfe6"/>`,
};

for (const on of [true, false])
  art[`sound-${on ? "on" : "off"}`] = {
    box: "0 0 40 40",
    body: `<path d="M5 15 Q5 13 7 13 H13 L22 6 Q24 5 24 8 V32 Q24 35 22 34 L13 27 H7 Q5 27 5 25 Z" fill="#7a5ad1"/><path d="${on ? "M29 14 Q33 20 29 26 M33 9 Q40 20 33 31" : "M29 15 L38 25 M38 15 L29 25"}" fill="none" stroke="#7a5ad1" stroke-width="3.5" stroke-linecap="round"/>`,
  };

/** 로비 아래에 깔리는 언덕. */
const [hillA, hillAFill] = shade("#b9ec86", "#7fcf5d");
const [hillB, hillBFill] = shade("#97de72", "#58b84f");
const flower = (x: number, y: number, c: string) =>
  `<g transform="translate(${x} ${y})"><path d="M0 0 v12" stroke="#4a9c45" stroke-width="2.5"/><g fill="${c}"><circle cx="0" cy="-5" r="4"/><circle cx="5" cy="-1" r="4"/><circle cx="3" cy="4" r="4"/><circle cx="-3" cy="4" r="4"/><circle cx="-5" cy="-1" r="4"/></g><circle r="3" fill="#ffd95a"/></g>`;
const bush = (x: number, y: number, s: number) =>
  `<g transform="translate(${x} ${y}) scale(${s})"><rect x="-4" y="0" width="8" height="26" rx="3" fill="#b27343"/><circle cy="-10" r="24" fill="#4fb35a"/><circle cx="-14" cy="0" r="16" fill="#4fb35a"/><circle cx="14" cy="0" r="16" fill="#45a552"/><circle cx="-7" cy="-18" r="7" fill="#7fd07a"/></g>`;
art.hills = {
  box: "0 0 800 200",
  body: `${hillA}${hillB}<path d="M0 90 Q110 20 260 74 Q420 130 560 58 Q690 0 800 70 V200 H0 Z" fill="${hillAFill}"/>${bush(96, 50, 1)}${bush(640, 34, 1.1)}${bush(700, 44, 0.7)}<path d="M0 140 Q160 84 330 134 Q520 186 800 112 V200 H0 Z" fill="${hillBFill}"/>${flower(60, 140, "#ffffff")}${flower(196, 136, "#ff9db0")}${flower(430, 168, "#ffffff")}${flower(560, 162, "#c9a6ff")}${flower(720, 150, "#ff9db0")}`,
};

// ───────── 과일 종치기 ─────────

const fruit = (name: string, body: string, x: number, y: number, s: number) => {
  art[`fruit-${name}`] = { box: "0 0 60 60", body: body + face(x, y, s) };
};
{
  const [d, f] = shade("#ff7a86", "#e8304d");
  fruit(
    "0",
    `${d}<path d="M30 56 C10 46 3 28 11 18 C18 11 26 14 30 17 C34 14 42 11 49 18 C57 28 50 46 30 56 Z" fill="${f}"/><g fill="#ffe08a"><circle cx="17" cy="25" r="1.5"/><circle cx="43" cy="25" r="1.5"/><circle cx="30" cy="22" r="1.5"/><circle cx="22" cy="46" r="1.5"/><circle cx="38" cy="46" r="1.5"/><circle cx="30" cy="51" r="1.5"/></g><path d="M30 18 Q18 21 13 12 Q22 13 25 9 Q28 6 30 1 Q32 6 35 9 Q38 13 47 12 Q42 21 30 18 Z" fill="#4fb35a"/>`,
    30,
    34,
    0.82,
  );
}
{
  const [d, f] = shade("#fff08a", "#ffc81f");
  fruit(
    "1",
    `${d}<path d="M12 8 Q17 3 21 8 Q22 28 36 36 Q46 41 55 38 Q59 43 53 48 Q38 60 22 50 Q6 38 12 8 Z" fill="${f}" stroke="#e8a516" stroke-width="1.5"/><path d="M12 9 Q13 2 18 2 Q22 3 21 9 Z" fill="#8a5a2b"/><path d="M53 39 Q58 39 57 44 L52 47 Z" fill="#8a5a2b"/>`,
    26,
    39,
    0.72,
  );
}
{
  const [d, f] = shade("#b58cf2", "#7440c4");
  fruit(
    "2",
    `${d}<path d="M30 14 Q31 7 37 3" fill="none" stroke="#7a4a2b" stroke-width="3" stroke-linecap="round"/><path d="M34 10 Q42 1 53 7 Q46 16 34 10 Z" fill="#4fb35a"/><circle cx="30" cy="35" r="22" fill="${f}"/><ellipse cx="19" cy="24" rx="6" ry="3.5" fill="#ffffff" fill-opacity="0.5" transform="rotate(-35 19 24)"/>`,
    30,
    36,
    0.9,
  );
}
{
  const [d, f] = shade("#c4ec6e", "#6fbf35");
  fruit(
    "3",
    `${d}<circle cx="30" cy="32" r="24" fill="${f}"/><circle cx="30" cy="32" r="19.5" fill="#f1fbd0"/><g fill="#c4ec7c"><path d="M30 30 L20 16 Q30 11 40 16 Z M32 31 L43 18 Q50 25 48.5 34 Z M28 31 L17 18 Q10 25 11.5 34 Z M32 34 L48 37 Q46 46 37 49 Z M28 34 L12 37 Q14 46 23 49 Z M30 35 L35 50 Q30 51.5 25 50 Z"/></g>`,
    30,
    33,
    0.86,
  );
}
for (const [mood, top, bottom] of [
  ["idle", "#ffe588", "#ffab2b"],
  ["happy", "#fff3a8", "#ffc02e"],
] as const) {
  const [d, f] = shade(top, bottom);
  art[`bell-${mood}`] = {
    box: "0 0 120 110",
    body: `${d}<circle cx="60" cy="14" r="9" fill="#ff5d7d"/><ellipse cx="57" cy="11" rx="3" ry="2" fill="#ffffff" fill-opacity="0.8"/><path d="M12 84 C12 40 32 22 60 22 C88 22 108 40 108 84 Z" fill="${f}" stroke="#e08a13" stroke-width="3"/><path d="M26 66 C29 46 38 36 50 33" fill="none" stroke="#ffffff" stroke-width="6" stroke-linecap="round" stroke-opacity="0.75"/><rect x="5" y="82" width="110" height="18" rx="9" fill="#b26a2f"/><rect x="5" y="82" width="110" height="9" rx="4.5" fill="#d48c4a"/>${face(62, 60, 1.35, mood)}`,
  };
}

// ───────── 보석 상인: 색뿐 아니라 모양도 다르다 ─────────

const gem = (
  name: string,
  top: string,
  bottom: string,
  edge: string,
  path: string,
  cut: string,
) => {
  const [d, f] = shade(top, bottom);
  art[`gem-${name}`] = {
    box: "0 0 48 48",
    body: `${d}<path d="${path}" fill="${f}" stroke="${edge}" stroke-width="2.5" stroke-linejoin="round"/>${cut}<ellipse cx="17" cy="15" rx="4.5" ry="2.4" fill="#ffffff" fill-opacity="0.9" transform="rotate(-30 17 15)"/>`,
  };
};
const cut = (d: string, o = 0.5) => `<path d="${d}" fill="#ffffff" fill-opacity="${o}"/>`;
gem(
  "0",
  "#ffffff",
  "#a9dcf5",
  "#6fb3d6",
  "M13 7 H35 L45 19 L24 43 L3 19 Z",
  cut("M13 7 L17 19 H3 Z M35 7 L31 19 H45 Z M17 19 H31 L24 43 Z", 0.6),
);
gem(
  "1",
  "#7cc0ff",
  "#2767e8",
  "#1c48b0",
  "M24 4 C34 17 41 23 41 31 A17 14 0 0 1 7 31 C7 23 14 17 24 4 Z",
  cut("M24 12 C30 21 34 25 34 31 A10 8 0 0 1 24 38 Z", 0.25),
);
gem(
  "2",
  "#7df0a8",
  "#17a65c",
  "#0d7a42",
  "M15 5 H33 L43 15 V33 L33 43 H15 L5 33 V15 Z",
  cut("M18 13 H30 L35 18 V30 L30 35 H18 L13 30 V18 Z", 0.3),
);
gem(
  "3",
  "#ff9aa8",
  "#e6264c",
  "#ad1233",
  "M24 43 C-3 25 5 4 24 14 C43 4 51 25 24 43 Z",
  cut("M24 14 L32 22 L24 43 L16 22 Z", 0.28),
);
gem(
  "4",
  "#8a83a8",
  "#35304f",
  "#1f1b33",
  "M24 4 L44 38 Q45 43 40 43 H8 Q3 43 4 38 Z",
  cut("M24 4 L30 28 L24 43 L18 28 Z", 0.25),
);
art["gem-5"] = art.coin;

// ───────── 주사위 ─────────

const pips: [number, number][][] = [
  [[50, 50]],
  [
    [30, 30],
    [70, 70],
  ],
  [
    [28, 28],
    [50, 50],
    [72, 72],
  ],
  [
    [30, 30],
    [70, 30],
    [30, 70],
    [70, 70],
  ],
  [
    [28, 28],
    [72, 28],
    [50, 50],
    [28, 72],
    [72, 72],
  ],
  [
    [30, 26],
    [70, 26],
    [30, 50],
    [70, 50],
    [30, 74],
    [70, 74],
  ],
];
pips.forEach((spots, i) => {
  const die = (body: string, low: string, pip: string, first: string) =>
    `<rect x="4" y="8" width="92" height="90" rx="26" fill="${low}"/><rect x="4" y="2" width="92" height="90" rx="26" fill="${body}"/><path d="M16 22 Q20 11 34 10" fill="none" stroke="#ffffff" stroke-width="7" stroke-linecap="round" stroke-opacity="0.7"/>${spots
      .map(
        ([x, y]) =>
          `<circle cx="${x}" cy="${y - 3}" r="${i === 0 ? 14 : 9.5}" fill="${i === 0 ? first : pip}"/>`,
      )
      .join("")}`;
  art[`die-${i + 1}`] = { box: "0 0 100 100", body: die("{c}", "{d}", "#ffffff", "#ffffff") };
  art[`die-${i + 1}-white`] = {
    box: "0 0 100 100",
    body: die("#fffdf8", "#dccfe0", "#5a4163", "#ff5d7d"),
  };
});

/** 카지노 여섯: 저마다 다른 색 차양과 문지기. */
(
  [
    ["#ff7a93", "chick"],
    ["#ff9f45", "bear"],
    ["#ffc933", "pig"],
    ["#5ecb8b", "frog"],
    ["#55b4f5", "penguin"],
    ["#b58cf2", "rabbit"],
  ] as const
).forEach(([color], i) => {
  const stripes = Array.from({ length: 8 }, (_, k) => {
    const x = k * 20;
    const c = k % 2 ? "#ffffff" : color;
    return `<path d="M${x} 6 H${x + 20} V28 A10 9 0 0 1 ${x} 28 Z" fill="${c}"/>`;
  }).join("");
  art[`awning-${i + 1}`] = {
    box: "0 0 160 40",
    body: `<rect x="0" y="2" width="160" height="8" rx="4" fill="${color}"/>${stripes}<path d="M0 10 H160" stroke="#4a3350" stroke-opacity="0.12" stroke-width="5"/>`,
  };
});

// ───────── 컬러 원카드 ─────────

art["card-skip"] = {
  box: "0 0 60 60",
  body: `<circle cx="30" cy="30" r="20" fill="none" stroke="#ffffff" stroke-width="9"/><path d="M17 43 L43 17" stroke="#ffffff" stroke-width="9"/>`,
};
art["card-turn"] = {
  box: "0 0 60 60",
  body: `<path d="M10 24 H40 M33 12 L46 24 L33 36" fill="none" stroke="#ffffff" stroke-width="7.5" stroke-linecap="round" stroke-linejoin="round" transform="translate(0 -5)"/><path d="M50 24 H20 M27 12 L14 24 L27 36" fill="none" stroke="#ffffff" stroke-width="7.5" stroke-linecap="round" stroke-linejoin="round" transform="translate(0 17)"/>`,
};
art.arrow = {
  box: "0 0 60 60",
  body: `<path d="M10 30 H46 M31 14 L48 30 L31 46" fill="none" stroke="#ffffff" stroke-width="9" stroke-linecap="round" stroke-linejoin="round"/>`,
};
/** 카드 바탕: 색 + 물방울무늬 + 흰 타원. */
art["card-base"] = {
  box: "0 0 80 120",
  body: `<rect x="1" y="3" width="78" height="117" rx="15" fill="{d}"/><rect x="0" y="0" width="80" height="116" rx="15" fill="#ffffff"/><rect x="5" y="5" width="70" height="106" rx="11" fill="{c}"/><ellipse cx="40" cy="58" rx="27" ry="42" fill="{l}" transform="rotate(24 40 58)"/>`,
};
const wheel = ["#ff5d6e", "#ffc02e", "#46bf72", "#4a94f7"]
  .map(
    (c, i) =>
      `<path d="M40 57 V21 A36 36 0 0 1 76 57 Z" fill="${c}" transform="rotate(${i * 90} 40 57)"/>`,
  )
  .join("");
const wildCard = (middle: string) =>
  `<rect x="1" y="3" width="78" height="117" rx="15" fill="#35255c"/><rect x="0" y="0" width="80" height="116" rx="15" fill="#ffffff"/><rect x="5" y="5" width="70" height="106" rx="11" fill="#5a4391"/><g transform="translate(6 8.5) scale(0.85)">${wheel}</g>${middle}`;
art["card-wild"] = {
  box: "0 0 80 120",
  body: wildCard(
    `<g transform="translate(18 35) scale(0.44)"><path d="${starPath}" fill="#ffffff"/>${face(50, 48, 1.2, "happy")}</g>`,
  ),
};
art["card-wild4"] = {
  box: "0 0 80 120",
  body: wildCard(`<circle cx="40" cy="57" r="20" fill="#5a4391"/>`),
};
art["card-back"] = {
  box: "0 0 80 120",
  body: `<rect x="1" y="3" width="78" height="117" rx="15" fill="#c43f6b"/><rect x="0" y="0" width="80" height="116" rx="15" fill="#ffffff"/><rect x="5" y="5" width="70" height="106" rx="11" fill="#ff7fa5"/><g fill="#ffffff" fill-opacity="0.28"><circle cx="18" cy="20" r="6"/><circle cx="62" cy="20" r="6"/><circle cx="40" cy="26" r="6"/><circle cx="18" cy="96" r="6"/><circle cx="62" cy="96" r="6"/><circle cx="40" cy="90" r="6"/></g><circle cx="40" cy="58" r="22" fill="#ffffff"/>${face(40, 56, 1.05, "sleep")}`,
};

// ───────── 비밀 코드: 검은 고양이 · 흰 고양이 타일 ─────────

for (const [name, top, bottom, low, inner, line] of [
  ["black", "#6a6190", "#3f3862", "#29234a", "#ff9db0", "#ffffff"],
  ["white", "#ffffff", "#eee6f5", "#c9bbd8", "#ffb5c8", ink],
] as const) {
  for (const open of [false, true]) {
    const [d, f] = shade(top, bottom);
    art[`code-${name}${open ? "-open" : ""}`] = {
      box: "0 0 80 116",
      body: `${d}<path d="M8 30 L10 5 Q11 1 15 4 L34 18 H46 L65 4 Q69 1 70 5 L72 30 Z" fill="${low}"/><path d="M15 20 L16 11 L25 18 Z M65 20 L64 11 L55 18 Z" fill="${inner}"/><rect x="3" y="18" width="74" height="98" rx="18" fill="${low}"/><rect x="3" y="14" width="74" height="96" rx="18" fill="${f}"/>${face(40, 33, 0.95, open ? "wow" : "sleep", line)}`,
    };
  }
}

// ───────── 숫자 타일 러미 ─────────

{
  const [d, f] = shade("#ffffff", "#fff1d6");
  const base = `${d}<rect x="1" y="5" width="58" height="75" rx="13" fill="#e2c391"/><rect x="1" y="0" width="58" height="74" rx="13" fill="${f}"/><path d="M9 17 Q10 8 19 7" fill="none" stroke="#ffffff" stroke-width="4" stroke-linecap="round"/>`;
  art["rummy-tile"] = {
    box: "0 0 60 80",
    body: `${base}<circle cx="30" cy="60" r="5" fill="{c}"/>`,
  };
  art["rummy-joker"] = {
    box: "0 0 60 80",
    body: `${base}<g transform="translate(5 12) scale(0.5)"><path d="${starPath}" fill="#c98bff"/>${face(50, 48, 1.2, "happy")}</g>`,
  };
}

// ───────── 벌레 몰이: 식기마다 손잡이 색이 다르다 ─────────

art["tool-0"] = {
  box: "-48 -18 96 36",
  body: `<g stroke="#ffffff" stroke-width="2"><path d="M8 -11 Q2 0 8 11 H16 V-11 Z" fill="#d5deea"/><path d="M12 -11 H41 Q45 -8.5 41 -6 H24 V-2.5 H42 Q46 0 42 2.5 H24 V6 H41 Q45 8.5 41 11 H12 Z" fill="#d5deea" stroke="#8c9bb0"/><rect x="-46" y="-6.5" width="54" height="13" rx="6.5" fill="#2fbfa0"/></g><path d="M-39 -2.5 H-8" stroke="#ffffff" stroke-width="2.5" stroke-linecap="round" stroke-opacity="0.6"/>`,
};
art["tool-1"] = {
  box: "-48 -18 96 36",
  body: `<path d="M-6 -7 H30 Q46 -5 45 3 Q36 9 -6 7 Z" fill="#e6ecf5" stroke="#8c9bb0" stroke-width="2"/><path d="M0 3 H34" stroke="#ffffff" stroke-width="3" stroke-linecap="round"/><rect x="-46" y="-7" width="44" height="14" rx="7" fill="#5a8df5" stroke="#ffffff" stroke-width="2"/><path d="M-39 -3 H-14" stroke="#ffffff" stroke-width="2.5" stroke-linecap="round" stroke-opacity="0.6"/>`,
};
art["tool-2"] = {
  box: "-48 -18 96 36",
  body: `<ellipse cx="29" cy="0" rx="17" ry="12" fill="#f0f3f8" stroke="#8c9bb0" stroke-width="2"/><ellipse cx="30" cy="1" rx="11" ry="7" fill="#c9d4e2"/><rect x="-46" y="-6.5" width="60" height="13" rx="6.5" fill="#ff7fa5" stroke="#ffffff" stroke-width="2"/><path d="M-39 -2.5 H-2" stroke="#ffffff" stroke-width="2.5" stroke-linecap="round" stroke-opacity="0.6"/>`,
};
{
  const [d, f] = shade("#ff8a7a", "#e0344c");
  // 위에서 본 무당벌레: 앞쪽이 위
  art.bug = {
    box: "-26 -32 52 58",
    body: `${d}<path d="M-12 -4 l-9 -5 M-14 5 h-9 M-12 13 l-8 6 M12 -4 l9 -5 M14 5 h9 M12 13 l8 6" stroke="#3b2a44" stroke-width="3.5" stroke-linecap="round"/><path d="M-5 -21 Q-8 -29 -13 -29 M5 -21 Q8 -29 13 -29" fill="none" stroke="#3b2a44" stroke-width="2.5" stroke-linecap="round"/><circle cx="0" cy="-13" r="11.5" fill="#3b2a44"/><ellipse cx="0" cy="5" rx="16.5" ry="18" fill="${f}"/><path d="M0 -11 V22" stroke="#3b2a44" stroke-width="2.5"/><g fill="#3b2a44"><circle cx="-8" cy="0" r="3.6"/><circle cx="8" cy="0" r="3.6"/><circle cx="-7" cy="11" r="3"/><circle cx="7" cy="11" r="3"/></g><circle cx="-5" cy="-17" r="4.2" fill="#ffffff"/><circle cx="5" cy="-17" r="4.2" fill="#ffffff"/><circle cx="-4.5" cy="-18" r="2.2" fill="#3b2a44"/><circle cx="4.5" cy="-18" r="2.2" fill="#3b2a44"/>`,
  };
}

// ───────── 빙글 비행기 ─────────

{
  const [d, f] = shade("#ff8b7d", "#e8394f");
  // 오른쪽으로 나는 비행기
  art.plane = {
    box: "-34 -30 68 60",
    body: `${d}<path d="M-6 -4 L-12 -26 Q-8 -30 -2 -26 L10 -4 Z M-6 4 L-12 26 Q-8 30 -2 26 L10 4 Z" fill="#ffc933" stroke="#f0931f" stroke-width="2"/><path d="M-22 -3 L-31 -14 H-24 L-14 -4 Z M-22 3 L-31 14 H-24 L-14 4 Z" fill="#ffc933"/><rect x="-28" y="-9" width="52" height="18" rx="9" fill="${f}"/><path d="M-19 -5 H4" stroke="#ffffff" stroke-width="3" stroke-linecap="round" stroke-opacity="0.6"/><circle cx="12" cy="-4" r="4" fill="#ffffff"/><circle cx="12" cy="4" r="4" fill="#ffffff"/><circle cx="13.5" cy="-4" r="2.1" fill="${ink}"/><circle cx="13.5" cy="4" r="2.1" fill="${ink}"/><ellipse cx="27" cy="0" rx="2.5" ry="13" fill="#ffffff" stroke="#c9bbd8"/><circle cx="25" cy="0" r="4" fill="#ffc933"/>`,
  };
}
{
  const [d, f] = shade("#fff6e8", "#f5dcb8");
  art.hut = {
    box: "0 0 80 80",
    body: `${d}<ellipse cx="40" cy="72" rx="34" ry="7" fill="#3d8a45" fill-opacity="0.45"/><rect x="17" y="36" width="46" height="36" rx="8" fill="${f}"/><path d="M40 6 L73 38 Q75 44 68 44 H12 Q5 44 7 38 Z" fill="#ff7a6b"/><path d="M40 12 L20 32" stroke="#ffffff" stroke-width="4" stroke-linecap="round" stroke-opacity="0.5"/>${face(40, 55, 1.02, "happy")}`,
  };
}

// ───────── 황야의 결투 ─────────

art.hat = {
  box: "0 0 100 56",
  body: `<ellipse cx="50" cy="42" rx="47" ry="11" fill="#8a5230"/><path d="M22 40 Q24 8 38 7 Q46 13 50 13 Q54 13 62 7 Q76 8 78 40 Q50 50 22 40 Z" fill="#b8733f"/><path d="M22 33 Q50 44 78 33 L78 40 Q50 51 22 40 Z" fill="#ff5d6e"/>`,
};
const west: Record<string, string> = {
  fire: `<path d="M30 3 L36 18 L51 9 L45 25 L59 31 L44 36 L50 53 L34 43 L25 57 L23 41 L6 48 L15 34 L1 26 L17 23 L11 7 L25 16 Z" fill="#ff7a3d"/><circle cx="30" cy="30" r="14" fill="#ffd95a"/>${face(30, 29, 0.72, "wow")}`,
  missed: `<path d="M6 21 H34 a8 8 0 1 0 -8 -8 M4 32 H47 a8 8 0 1 1 -8 9 M8 43 H26 a6 6 0 1 1 -6 6" fill="none" stroke="#59b8ea" stroke-width="6" stroke-linecap="round"/>`,
  beer: `<rect x="11" y="18" width="29" height="36" rx="7" fill="#ffbf3a"/><path d="M40 27 h6 a6 6 0 0 1 6 6 v7 a6 6 0 0 1 -6 6 h-6" fill="none" stroke="#e39a1c" stroke-width="5"/><path d="M8 22 a8 8 0 0 1 6 -13 a10 10 0 0 1 17 -2 a8 8 0 0 1 12 9 a6 6 0 0 1 -4 8 z" fill="#fffaf0"/>${face(25, 36, 0.68, "happy")}`,
  saloon: `<path d="M6 10 H28 Q27 28 17 28 Q7 28 6 10 Z M32 10 H54 Q53 28 43 28 Q33 28 32 10 Z" fill="#ff8fb4"/><path d="M7 17 H27 M33 17 H53" stroke="#ffffff" stroke-width="3" stroke-opacity="0.7"/><path d="M17 28 V47 M9 50 H25 M43 28 V47 M35 50 H51" stroke="#c9a6e0" stroke-width="5" stroke-linecap="round"/>`,
  stage: `<path d="M9 12 Q30 4 51 12 V38 Q30 44 9 38 Z" fill="#d98a4a"/><rect x="19" y="16" width="22" height="13" rx="4" fill="#fff0c4"/><path d="M9 34 H51" stroke="#9a5730" stroke-width="4"/><g fill="#fff0c4" stroke="#7a4326" stroke-width="4"><circle cx="17" cy="45" r="9"/><circle cx="43" cy="45" r="9"/></g>`,
  bank: `<path d="M19 17 Q2 34 9 49 Q30 59 51 49 Q58 34 41 17 Z" fill="#e0b06a"/><path d="M17 5 L23 14 H37 L43 5 Q36 9 30 5 Q24 9 17 5 Z" fill="#e0b06a"/><rect x="19" y="13" width="22" height="6" rx="3" fill="#ff5d6e"/>${face(30, 36, 0.9, "happy")}`,
  store: `<rect x="9" y="25" width="42" height="29" rx="4" fill="#fff0d0"/><path d="M6 10 H54 L58 24 H2 Z" fill="#ff7a6b"/><path d="M18 10 H28 L27 24 H15 Z M40 10 H48 L52 24 H40 Z" fill="#ffffff"/><rect x="33" y="33" width="12" height="21" rx="3" fill="#b8733f"/><rect x="15" y="32" width="12" height="11" rx="3" fill="#8fd6f7"/>`,
  steal: `<path d="M14 52 V31 L7 23 Q7 16 13 18 L19 24 V11 Q22 6 26 11 V21 L27 8 Q30 3 34 8 V21 L36 11 Q40 7 43 12 V27 L46 20 Q51 18 52 23 L47 40 V52 Z" fill="#7fc98a"/><rect x="12" y="44" width="37" height="10" rx="4" fill="#3f8f5a"/>`,
  drop: `<ellipse cx="30" cy="46" rx="24" ry="9" fill="#4a3350"/><g transform="rotate(14 30 20)"><rect x="19" y="3" width="22" height="31" rx="5" fill="#ffffff" stroke="#d9c9e0" stroke-width="2"/>${face(30, 17, 0.55, "sad")}</g>`,
  duel: `<path d="M9 9 L42 42 M51 9 L18 42" stroke="#c3d0e0" stroke-width="8" stroke-linecap="round"/><path d="M34 50 L50 34 M10 34 L26 50" stroke="#ffb02e" stroke-width="6" stroke-linecap="round"/><path d="M43 43 L51 51 M17 43 L9 51" stroke="#b8733f" stroke-width="7" stroke-linecap="round"/>`,
  raid: `<path d="M19 5 Q53 30 19 55" fill="none" stroke="#c97b3f" stroke-width="6" stroke-linecap="round"/><path d="M19 5 V55" stroke="#ffffff" stroke-width="2.5"/><path d="M5 30 H46" stroke="#8a5230" stroke-width="4"/><path d="M42 20 L57 30 L42 40 Z" fill="#ff5d6e"/><path d="M4 23 L12 30 L4 37 Z" fill="#59b8ea"/>`,
  gatling: `<path d="M5 15 H40 M5 23 H40 M5 31 H40" stroke="#8c9bb0" stroke-width="6" stroke-linecap="round"/><rect x="35" y="9" width="17" height="28" rx="5" fill="#ff9f45"/><circle cx="35" cy="45" r="11" fill="none" stroke="#8a5230" stroke-width="5"/><path d="M35 35 V55 M25 45 H45" stroke="#8a5230" stroke-width="3"/>`,
  barrel: `<path d="M16 6 H44 Q56 30 44 55 H16 Q4 30 16 6 Z" fill="#d98a4a"/><path d="M11 17 H49 M11 44 H49" stroke="#8c9bb0" stroke-width="5"/>${face(30, 30, 0.95)}`,
  mustang: `<path d="M17 55 V37 L8 35 Q3 28 9 22 L22 12 L25 3 L33 11 Q52 18 50 55 Z" fill="#c97b3f"/><path d="M32 10 Q56 16 53 47" fill="none" stroke="#5b3a4a" stroke-width="7" stroke-linecap="round"/><circle cx="24" cy="23" r="3.4" fill="${ink}"/><circle cx="25" cy="22" r="1.2" fill="#ffffff"/><circle cx="11" cy="29" r="1.8" fill="#5b3a4a"/><ellipse cx="21" cy="31" rx="4" ry="2.5" fill="#ff7f9c" fill-opacity="0.7"/>`,
  scope: `<path d="M5 37 L38 18 L46 32 L13 50 Q4 48 5 37 Z" fill="#ffb02e"/><path d="M36 13 L49 6 Q58 10 57 22 L45 30 Z" fill="#59b8ea" stroke="#ffffff" stroke-width="2"/><path d="M16 35 L34 25" stroke="#ffffff" stroke-width="3" stroke-linecap="round" stroke-opacity="0.7"/>`,
  jail: `<rect x="6" y="6" width="48" height="48" rx="8" fill="#6b6785"/>${face(30, 31, 0.95, "sad", "#ffffff")}<path d="M15 6 V54 M30 6 V54 M45 6 V54" stroke="#c3d0e0" stroke-width="4.5"/><rect x="6" y="6" width="48" height="48" rx="8" fill="none" stroke="#c3d0e0" stroke-width="5"/>`,
  dynamite: `<g transform="rotate(10 30 34)"><rect x="9" y="19" width="13" height="34" rx="5" fill="#ff6b62"/><rect x="24" y="19" width="13" height="34" rx="5" fill="#f2485a"/><rect x="39" y="19" width="13" height="34" rx="5" fill="#ff6b62"/><rect x="7" y="41" width="47" height="7" rx="3" fill="#4a3350"/>${face(30, 30, 0.75, "wow")}</g><path d="M35 18 Q36 6 46 8" fill="none" stroke="#8a5230" stroke-width="3"/><circle cx="50" cy="8" r="6" fill="#ffc933"/>`,
  gun: `<path d="M5 18 Q5 13 10 13 H53 Q57 14 56 19 L55 26 Q54 29 50 29 H33 L28 51 Q27 55 22 55 H13 Q8 55 10 49 L17 29 H9 Q5 28 5 24 Z" fill="#8c9bb0"/><path d="M17 29 H33 L28 51 Q27 55 22 55 H13 Q8 55 10 49 Z" fill="#b8733f"/><path d="M11 18 H48" stroke="#ffffff" stroke-width="3" stroke-linecap="round" stroke-opacity="0.7"/><path d="M33 30 q3 9 -6 9" fill="none" stroke="#6b7a90" stroke-width="3"/>`,
};
for (const [kind, body] of Object.entries(west)) art[`west-${kind}`] = { box: "0 0 60 60", body };

for (const [suit, color, d] of [
  ["H", "#e8344e", "M10 18 C-2 10 2 1 10 5 C18 1 22 10 10 18 Z"],
  ["D", "#e8344e", "M10 1 L18 10 L10 19 L2 10 Z"],
  ["S", ink, "M10 1 C22 10 17 17 11 14 L13 19 H7 L9 14 C3 17 -2 10 10 1 Z"],
  [
    "C",
    ink,
    "M10 2 a4 4 0 0 1 3 7 a4 4 0 1 1 -2 5 L13 19 H7 L9 14 a4 4 0 1 1 -2 -5 a4 4 0 0 1 3 -7 Z",
  ],
])
  art[`suit-${suit}`] = { box: "0 0 20 20", body: `<path d="${d}" fill="${color}"/>` };

// 게임 배경의 물방울무늬 (전용 앱이 이어 붙여 쓴다)
art.dots = {
  box: "0 0 128 128",
  body: '<circle cx="32" cy="32" r="16" fill="#fff" fill-opacity="0.2"/><circle cx="96" cy="96" r="9" fill="#fff" fill-opacity="0.15"/>',
};

const badge = (name: string, color: string, dark: string, mark: string) => {
  art[`role-${name}`] = {
    box: "0 0 40 40",
    body: `<circle cx="20" cy="21" r="18" fill="${dark}"/><circle cx="20" cy="19" r="18" fill="${color}"/>${mark}`,
  };
};
badge(
  "Sheriff",
  "#ffc933",
  "#e0931a",
  `<path d="M20 6 L23.5 14.5 L32.5 15.2 L25.7 21 L27.8 30 L20 25.2 L12.2 30 L14.3 21 L7.5 15.2 L16.5 14.5 Z" fill="#ffffff"/>`,
);
badge(
  "Deputy",
  "#59b8ea",
  "#2f86bd",
  `<path d="M20 7 L30 11 V19 Q30 27 20 32 Q10 27 10 19 V11 Z" fill="#ffffff"/>`,
);
badge(
  "Outlaw",
  "#ff6b62",
  "#c93a44",
  `<path d="M9 14 H31 Q32 26 20 32 Q8 26 9 14 Z" fill="#ffffff"/><circle cx="15" cy="19" r="2.5" fill="#c93a44"/><circle cx="25" cy="19" r="2.5" fill="#c93a44"/>`,
);
badge(
  "Renegade",
  "#b58cf2",
  "#7a4fc4",
  `<path d="M7 13 Q20 18 33 13 Q33 27 25 26 Q20 25 20 22 Q20 25 15 26 Q7 27 7 13 Z" fill="#ffffff"/><ellipse cx="14" cy="19" rx="3" ry="2.2" fill="#7a4fc4"/><ellipse cx="26" cy="19" rx="3" ry="2.2" fill="#7a4fc4"/>`,
);

// ───────── 성과 길: 위에서 내려다본 마을 ─────────

const caps: Record<string, string> = {
  "0": "M0 0 Q50 52 100 0 Z",
  "0,1,2,3": "M0 0 H100 V100 H0 Z",
  "0,3": "M0 0 H100 Q88 88 0 100 Z",
  "1,3": "M0 0 Q50 34 100 0 V100 Q50 66 0 100 Z",
  "0,2": "M0 0 H100 Q66 50 100 100 H0 Q34 50 0 0 Z",
  "0,1,3": "M0 0 H100 V100 Q50 58 0 100 Z",
};
const house = (x: number, y: number, c: string, s = 1) =>
  `<g transform="translate(${x} ${y}) scale(${s})"><rect x="-8" y="-5" width="16" height="13" rx="3" fill="#7a4326" fill-opacity="0.35"/><rect x="-8" y="-7" width="16" height="7" rx="2" fill="${c}"/><rect x="-8" y="-1" width="16" height="7" rx="2" fill="${c}" fill-opacity="0.78"/><path d="M-7 -0.5 H7" stroke="#ffffff" stroke-width="1.5" stroke-opacity="0.7"/></g>`;
const houses: Record<string, string> = {
  "0": house(40, 10, "#ff7a6b") + house(60, 11, "#59b8ea") + house(50, 17, "#ffc02e", 0.8),
  "0,1,2,3":
    house(28, 28, "#ff7a6b", 1.2) +
    house(70, 30, "#59b8ea", 1.2) +
    house(30, 70, "#ffc02e", 1.2) +
    house(72, 72, "#ff8fb4", 1.2),
  "0,3": house(48, 14, "#ff7a6b") + house(14, 50, "#59b8ea") + house(48, 44, "#ffc02e", 1.1),
  "1,3": house(16, 40, "#ff7a6b") + house(84, 60, "#59b8ea") + house(70, 40, "#ffc02e", 0.9),
  "0,2": house(38, 14, "#ff7a6b") + house(62, 86, "#59b8ea") + house(60, 20, "#ffc02e", 0.9),
  "0,1,3":
    house(22, 18, "#ff7a6b", 1.1) +
    house(78, 18, "#59b8ea", 1.1) +
    house(18, 58, "#ffc02e") +
    house(82, 58, "#ff8fb4"),
};
const tree = (x: number, y: number, r: number) =>
  `<circle cx="${x + 1}" cy="${y + 2}" r="${r}" fill="#3d8a45" fill-opacity="0.5"/><circle cx="${x}" cy="${y}" r="${r}" fill="#54b862"/><circle cx="${x - r * 0.3}" cy="${y - r * 0.3}" r="${r * 0.4}" fill="#8fdc85"/>`;
const sheep = (x: number, y: number) =>
  `<g transform="translate(${x} ${y})"><circle cx="-3" r="4" fill="#ffffff"/><circle cx="3" r="4" fill="#ffffff"/><circle cy="-2.5" r="4" fill="#ffffff"/><circle cy="2.5" r="4" fill="#ffffff"/><circle cx="7" cy="-1" r="2.8" fill="#5b4a5e"/></g>`;

for (const [id, t] of Object.entries(tiles)) {
  const [d, f] = shade("#b4e57e", "#96d666");
  let body = `${d}<rect width="100" height="100" fill="${f}"/>`;
  for (const [a = 0, b] of t.roads) {
    const path = b === undefined ? "M50 0 V50" : b - a === 2 ? "M50 0 V100" : "M50 0 Q50 50 100 50";
    body += `<g transform="rotate(${a * 90} 50 50)" fill="none"><path d="${path}" stroke="#c79a62" stroke-width="16"/><path d="${path}" stroke="#ffeec9" stroke-width="11"/><path d="${path}" stroke="#e8c994" stroke-width="2" stroke-dasharray="5 6"/></g>`;
  }
  if (t.roads.length > 2)
    body += `<circle cx="50" cy="50" r="13" fill="#c79a62"/><circle cx="50" cy="50" r="10.5" fill="#cfd8e3"/><circle cx="50" cy="50" r="6.5" fill="#59c2ff"/><circle cx="48" cy="48" r="2" fill="#ffffff"/>`;
  for (const city of t.cities) {
    const key = city.length === 1 ? "0" : city.join();
    const spin = city.length === 1 ? (city[0] ?? 0) * 90 : 0;
    body += `<g transform="rotate(${spin} 50 50)"><path d="${caps[key]}" fill="#f5cf9a" stroke="#b5774a" stroke-width="7" stroke-linejoin="round"/><path d="${caps[key]}" fill="none" stroke="#ffe9c4" stroke-width="2.5" stroke-linejoin="round" stroke-dasharray="6 4"/>${houses[key]}</g>`;
  }
  // 빈 들판에 나무와 양 (길 · 도시가 없는 귀퉁이만)
  const busy = new Set([...t.cities.flat(), ...t.cities.flat().map((e) => (e + 3) % 4)]);
  if (!busy.has(1)) body += tree(83, 84, 8) + tree(70, 90, 5);
  if (!busy.has(2)) body += t.monastery || t.roads.length > 2 ? tree(14, 86, 6) : sheep(18, 82);
  if (!busy.has(3)) body += tree(15, 16, 6);
  if (t.shield)
    body += `<path d="M11 10 h20 v11 q0 11 -10 15 q-10 -4 -10 -15 z" fill="#4a94f7" stroke="#ffffff" stroke-width="2.5"/><path d="M21 14 l2 4.5 4.8 .5 -3.6 3.2 1 4.8 -4.2 -2.5 -4.2 2.5 1 -4.8 -3.6 -3.2 4.8 -.5 z" fill="#ffd95a"/>`;
  art[`castle-${id}`] = { box: "0 0 100 100", body };
}
/** 수도원은 타일을 돌려도 바로 서 있게 따로 얹는다. */
art.monastery = {
  box: "0 0 100 100",
  body: `<ellipse cx="50" cy="69" rx="25" ry="6" fill="#3d8a45" fill-opacity="0.35"/><rect x="30" y="43" width="40" height="27" rx="5" fill="#fff6e8"/><path d="M50 21 L77 45 Q76 49 72 48 H28 Q24 49 23 45 Z" fill="#b58cf2"/><path d="M50 24 V10 M44 15.5 H56" stroke="#ffb02e" stroke-width="4" stroke-linecap="round"/>${face(50, 57, 0.8, "happy")}`,
};
/** 말: 자리 색 옷을 입은 꼬마. */
art.follower = {
  box: "0 0 40 44",
  body: `<ellipse cx="20" cy="39" rx="14" ry="4" fill="#4a3350" fill-opacity="0.3"/><path d="M20 15 Q35 20 34 37 Q20 43 6 37 Q5 20 20 15 Z" fill="{c}" stroke="#ffffff" stroke-width="2.5"/><circle cx="20" cy="13" r="11" fill="{l}" stroke="#ffffff" stroke-width="2.5"/>${face(20, 13, 0.52)}`,
};

// ───────── 뽑기 ─────────

{
  const [d, f] = shade("#fffdf2", "#ffd36e");
  art.pin = {
    box: "0 0 40 40",
    body: `${d}<circle cx="20" cy="22" r="18" fill="#b9793a" fill-opacity="0.45"/><circle cx="20" cy="19" r="18" fill="${f}" stroke="#e39a34" stroke-width="3"/><ellipse cx="14" cy="12" rx="5" ry="3.4" fill="#ffffff" transform="rotate(-30 14 12)"/>`,
  };
}
{
  // 위에서 본 버섯 갓: 부딪히면 튀는 자리라 판정과 같은 동그라미로 그린다
  const [d, f] = shade("#ff9fb4", "#ee3f66");
  art.mushroom = {
    box: "0 0 100 100",
    body: `${d}<circle cx="50" cy="54" r="46" fill="#9c2446" fill-opacity="0.5"/><circle cx="50" cy="49" r="47" fill="${f}" stroke="#ffffff" stroke-width="4"/><g fill="#ffffff" fill-opacity="0.92"><circle cx="50" cy="15" r="8"/><circle cx="20" cy="31" r="7"/><circle cx="80" cy="31" r="7"/><circle cx="17" cy="66" r="6"/><circle cx="83" cy="66" r="6"/><circle cx="50" cy="86" r="7"/></g>${face(50, 48, 1.45, "happy")}`,
  };
}

art.honey = {
  box: "0 0 100 100",
  body: `<ellipse cx="50" cy="56" rx="45" ry="42" fill="#8a4a12"/><ellipse cx="50" cy="52" rx="45" ry="42" fill="#e58a2c"/><ellipse cx="50" cy="42" rx="40" ry="29" fill="#8a4a12"/><ellipse cx="50" cy="44" rx="35" ry="24" fill="#ffc53d"/><path d="M18 50 Q22 84 28 64 Q33 54 38 74 Q42 86 46 66" fill="#ffc53d"/><ellipse cx="38" cy="36" rx="11" ry="5" fill="#ffffff" fill-opacity="0.75"/>`,
};

// ───────── 체스 · 장기 · 바둑 ─────────

/** 체스 말: 몸 색 {c}, 밝은 면 {l}, 테두리 {d}. 모두 같은 받침 위에 선다. */
const chessTops: Record<string, string> = {
  p: `<circle cx="50" cy="34" r="15"/><path d="M39 47 H61 Q60 62 69 76 H31 Q40 62 39 47 Z"/>`,
  r: `<path d="M28 18 H39 V26 H45 V18 H55 V26 H61 V18 H72 V37 L64 43 L67 76 H33 L36 43 L28 37 Z"/>`,
  n: `<path d="M34 76 Q31 58 47 47 L33 52 Q24 53 22 44 L40 23 L42 12 L52 20 Q76 26 72 76 Z"/>`,
  b: `<circle cx="50" cy="12" r="5"/><path d="M50 16 Q71 32 62 48 H38 Q29 32 50 16 Z"/><path d="M40 48 H60 Q60 63 68 76 H32 Q40 63 40 48 Z"/>`,
  q: `<path d="M34 76 L22 30 L36 44 L40 22 L50 41 L60 22 L64 44 L78 30 L66 76 Z"/><circle cx="22" cy="27" r="5"/><circle cx="40" cy="18" r="5"/><circle cx="60" cy="18" r="5"/><circle cx="78" cy="27" r="5"/>`,
  k: `<path d="M46 6 H54 V12 H60 V20 H54 V30 H46 V20 H40 V12 H46 Z"/><path d="M50 40 Q56 26 68 30 Q82 36 72 54 L66 76 H34 L28 54 Q18 36 32 30 Q44 26 50 40 Z"/>`,
};
const chessMarks: Record<string, string> = {
  p: "",
  r: `<path d="M37 45 H63" fill="none" stroke="{d}" stroke-width="3"/>`,
  n: `<circle cx="45" cy="33" r="3.6" fill="{d}"/><path d="M58 26 Q68 42 65 70" fill="none" stroke="{d}" stroke-width="3" stroke-linecap="round"/>`,
  b: `<path d="M53 24 L46 36" stroke="{d}" stroke-width="4" stroke-linecap="round"/><path d="M39 49 H61" stroke="{d}" stroke-width="3"/>`,
  q: `<path d="M33 67 H67" stroke="{d}" stroke-width="3"/>`,
  k: `<path d="M50 42 V58 M34 67 H66" stroke="{d}" stroke-width="3" stroke-linecap="round"/>`,
};
for (const [id, top] of Object.entries(chessTops)) {
  art[`chess-${id}`] = {
    box: "0 0 100 100",
    body: `<ellipse cx="50" cy="93" rx="33" ry="5" fill="${ink}" fill-opacity="0.25"/><g fill="{c}" stroke="{d}" stroke-width="4" stroke-linejoin="round">${top}<path d="M29 76 H71 Q79 80 79 91 H21 Q21 80 29 76 Z"/></g><path d="M30 84 H60" stroke="{l}" stroke-width="4" stroke-linecap="round"/>${chessMarks[id]}`,
  };
}

/** 장기 말: 여덟 모 나무 조각. 글자는 화면이 얹는다. */
const [woodDefs, woodFill] = shade("#fff3d6", "#f2cd8c");
art["janggi-piece"] = {
  box: "0 0 100 100",
  body: `${woodDefs}<path d="M31 8 H69 L95 34 V70 L69 96 H31 L5 70 V34 Z" fill="#b9793a"/><path d="M31 3 H69 L95 29 V65 L69 91 H31 L5 65 V29 Z" fill="${woodFill}" stroke="#d99a4e" stroke-width="2.5"/><path d="M34 11 H66 L87 32 V62 L66 83 H34 L13 62 V32 Z" fill="none" stroke="{c}" stroke-width="3"/>`,
};

const [blackDefs, blackFill] = shade("#6d6580", "#29233a");
const [whiteDefs, whiteFill] = shade("#ffffff", "#e3dcea");
for (const [id, defs, fill, edge] of [
  ["go-b", blackDefs, blackFill, "#1d1829"],
  ["go-w", whiteDefs, whiteFill, "#b7a9c4"],
] as const) {
  art[id] = {
    box: "0 0 60 60",
    body: `${defs}<ellipse cx="30" cy="33" rx="27" ry="26" fill="${edge}"/><circle cx="30" cy="29" r="26.5" fill="${fill}"/><ellipse cx="21" cy="17" rx="8" ry="4.5" fill="#ffffff" fill-opacity="${id === "go-b" ? 0.35 : 0.95}" transform="rotate(-28 21 17)"/>`,
  };
}

/** 이미 만든 그림을 다른 그림 안에 놓는다. */
const put = (
  id: string,
  x: number,
  y: number,
  s: number,
  turn = 0,
  color?: [string, string, string],
) => {
  const drawing = art[id] as Drawing;
  const [left = 0, up = 0, w = 0, h = 0] = drawing.box.split(" ").map(Number);
  let body = drawing.body;
  if (color)
    body = body.replaceAll("{c}", color[0]).replaceAll("{l}", color[1]).replaceAll("{d}", color[2]);
  return `<g transform="translate(${x} ${y}) rotate(${turn}) scale(${s}) translate(${-left - w / 2} ${-up - h / 2})">${body}</g>`;
};

// ───────── 주차장 탈출 ─────────

/** 위에서 본 차. 오른쪽을 보고, 세로로 선 차는 화면이 돌린다. 색 {c} · {l} · {d}. */
for (const length of [2, 3]) {
  const w = length * 100;
  const wheel = (x: number) =>
    `<rect x="${x}" y="5" width="30" height="12" rx="6" fill="${ink}"/><rect x="${x}" y="83" width="30" height="12" rx="6" fill="${ink}"/>`;
  const roof =
    length === 2
      ? `<rect x="62" y="24" width="74" height="50" rx="16" fill="{l}"/>`
      : `<rect x="20" y="20" width="168" height="58" rx="12" fill="{l}"/><path d="M62 24 V74 M104 24 V74 M146 24 V74" stroke="{c}" stroke-width="5" stroke-linecap="round"/>`;
  art[`car-${length}`] = {
    box: `0 0 ${w} 100`,
    body: `${wheel(30)}${wheel(w - 62)}<rect x="8" y="13" width="${w - 16}" height="76" rx="26" fill="{d}"/><rect x="8" y="10" width="${w - 16}" height="74" rx="26" fill="{c}"/>${roof}<path d="M${w - 58} 24 Q${w - 40} 48 ${w - 58} 74 L${w - 44} 70 Q${w - 30} 48 ${w - 44} 27 Z" fill="#cdefff"/><rect x="${w - 18}" y="20" width="9" height="16" rx="4" fill="#fff3a8"/><rect x="${w - 18}" y="60" width="9" height="16" rx="4" fill="#fff3a8"/>`,
  };
}
art["car-me"] = {
  box: "0 0 200 100",
  body: `${(art["car-2"] as Drawing).body.replaceAll("{c}", "#ff5d6e").replaceAll("{l}", "#ff8a96").replaceAll("{d}", "#c93a4d")}${face(98, 47, 1.25, "happy")}`,
};

// ───────── 세계 땅부자 ─────────

art["world-start"] = {
  box: "0 0 100 100",
  body: `<path d="M26 92 V12" stroke="#a8652d" stroke-width="8" stroke-linecap="round"/><path d="M30 14 Q50 2 66 14 T94 14 V54 Q78 66 62 54 T30 54 Z" fill="#46bf72"/>${face(62, 34, 0.9, "happy")}`,
};
art["world-card"] = {
  box: "0 0 100 100",
  body: `<rect x="20" y="12" width="60" height="80" rx="12" fill="#c98a18" transform="rotate(-8 50 52)"/><rect x="20" y="8" width="60" height="80" rx="12" fill="#ffd974" transform="rotate(-8 50 48)"/><path d="M50 22 L57 39 L75 40 L61 52 L66 70 L50 60 L34 70 L39 52 L25 40 L43 39 Z" fill="#ffffff" transform="rotate(-8 50 48)"/>`,
};
art["world-fog"] = {
  box: "0 0 100 100",
  body: `<path d="M22 70 a18 18 0 0 1 4 -36 a26 26 0 0 1 48 -4 a20 20 0 0 1 6 40 z" fill="#c9d3df"/><path d="M16 82 H70 M34 94 H86" stroke="#a9b7c9" stroke-width="7" stroke-linecap="round"/>${face(50, 50, 1, "sleep")}`,
};
art["world-festival"] = {
  box: "0 0 100 100",
  body: `<path d="M50 10 L92 48 H8 Z" fill="#ff5d6e"/><path d="M50 10 L64 48 H36 Z" fill="#ffffff"/><path d="M14 48 H86 V88 q0 4 -4 4 H18 q-4 0 -4 -4 z" fill="#fff0d8"/><path d="M50 58 q-14 10 -14 34 h28 q0 -24 -14 -34 z" fill="#9a62e6"/><path d="M50 12 V0 L68 6 L50 11 Z" fill="#ffc02e"/><path d="M8 48 q7 12 14 0 q7 12 14 0 q7 12 14 0 q7 12 14 0 q7 12 14 0 q7 12 14 0 z" fill="#ffc02e"/>`,
};
art["world-fly"] = {
  box: "0 0 100 100",
  body: `<path d="M8 58 Q14 42 40 42 L84 40 Q96 42 94 52 Q90 62 74 62 L26 66 Q12 66 8 58 Z" fill="#ffffff"/><path d="M14 46 L6 24 H18 L32 43 Z M42 58 L30 90 H44 L66 59 Z M44 43 L38 22 H48 L64 41 Z" fill="#4a94f7"/><path d="M78 46 h8 q4 2 3 6 h-13 z" fill="#8fdcff"/><path d="M38 51 h3 M50 51 h3 M62 51 h3" stroke="#4a94f7" stroke-width="6" stroke-linecap="round"/>`,
};
art["world-sea"] = {
  box: "0 0 100 100",
  body: `<path d="M50 88 V26" stroke="#a8652d" stroke-width="6" stroke-linecap="round"/><path d="M8 46 Q14 12 50 12 Q86 12 92 46 Q82 36 71 46 Q60 36 50 46 Q40 36 29 46 Q18 36 8 46 Z" fill="#ff8a5c"/><path d="M29 46 Q32 20 50 12 Q68 20 71 46 Q60 36 50 46 Q40 36 29 46 Z" fill="#fff0d8"/><path d="M4 84 q12 -10 23 0 t23 0 t23 0 t23 0 V98 H4 Z" fill="#4fb6e8"/>`,
};
/** 건물 셋: 별장 · 빌딩 · 호텔. 섬마을의 마을 · 읍내도 같은 집을 쓴다. */
const roofed = (x: number, y: number, w: number, h: number) =>
  `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="4" fill="{c}" stroke="{d}" stroke-width="4"/><path d="M${x - 6} ${y + 4} L${x + w / 2} ${y - w * 0.55} L${x + w + 6} ${y + 4} Z" fill="{l}" stroke="{d}" stroke-width="4" stroke-linejoin="round"/>`;
const windows = (at: [number, number][]) =>
  at
    .map(([x, y]) => `<rect x="${x}" y="${y}" width="11" height="12" rx="2" fill="#fff6d0"/>`)
    .join("");
art["house-1"] = {
  box: "0 0 100 100",
  body: `${roofed(24, 48, 52, 42)}<path d="M43 90 V70 q7 -8 14 0 V90 Z" fill="#fff6d0"/>`,
};
art["house-2"] = {
  box: "0 0 100 100",
  body: `${roofed(46, 60, 42, 30)}<rect x="12" y="24" width="42" height="66" rx="4" fill="{c}" stroke="{d}" stroke-width="4"/><path d="M8 28 L33 6 L58 28 Z" fill="{l}" stroke="{d}" stroke-width="4" stroke-linejoin="round"/>${windows(
    [
      [20, 38],
      [35, 38],
      [20, 58],
      [35, 58],
      [66, 70],
    ],
  )}`,
};
art["house-3"] = {
  box: "0 0 100 100",
  body: `<rect x="6" y="44" width="88" height="46" rx="4" fill="{c}" stroke="{d}" stroke-width="4"/><rect x="28" y="18" width="44" height="72" rx="4" fill="{l}" stroke="{d}" stroke-width="4"/><path d="M50 2 l4 8 9 1 -7 6 2 9 -8 -5 -8 5 2 -9 -7 -6 9 -1 z" fill="#ffc02e"/>${windows(
    [
      [36, 34],
      [53, 34],
      [36, 52],
      [53, 52],
      [12, 54],
      [77, 54],
      [12, 71],
      [77, 71],
    ],
  )}<path d="M43 90 V74 h14 V90 Z" fill="{d}"/>`,
};

// ───────── 섬마을 만들기 ─────────

/** 자원 다섯: 나무 · 벽돌 · 양털 · 밀 · 돌. */
art["good-0"] = {
  box: "0 0 60 60",
  body: `<rect x="6" y="32" width="44" height="17" rx="8.5" fill="#a8652d"/><rect x="12" y="13" width="44" height="17" rx="8.5" fill="#c07a3a"/><circle cx="48" cy="40.5" r="8.5" fill="#f2cd8c"/><circle cx="48" cy="40.5" r="4" fill="none" stroke="#a8652d" stroke-width="2"/><circle cx="20" cy="21.5" r="8.5" fill="#f2cd8c"/><circle cx="20" cy="21.5" r="4" fill="none" stroke="#a8652d" stroke-width="2"/>`,
};
art["good-1"] = {
  box: "0 0 60 60",
  body: `<path d="M8 28 L22 18 H54 V36 L40 48 H8 Z" fill="#b5432d"/><path d="M8 28 L22 18 H54 L40 28 Z" fill="#ff9a78"/><rect x="8" y="28" width="32" height="20" rx="2" fill="#e8654a"/><path d="M15 35 h10 M22 42 h11" stroke="#b5432d" stroke-width="3" stroke-linecap="round"/>`,
};
art["good-2"] = {
  box: "0 0 60 60",
  body: `<path d="M20 44 V54 M40 44 V54" stroke="#6b5a70" stroke-width="5" stroke-linecap="round"/><path d="M14 44 a10 10 0 0 1 -4 -17 a11 11 0 0 1 13 -14 a12 12 0 0 1 19 2 a10 10 0 0 1 10 15 a9 9 0 0 1 -8 14 z" fill="#ffffff" stroke="#cfc3da" stroke-width="2.5"/><ellipse cx="30" cy="31" rx="12" ry="11" fill="#6b5a70"/><circle cx="26" cy="29" r="2.2" fill="#ffffff"/><circle cx="34" cy="29" r="2.2" fill="#ffffff"/>`,
};
art["good-3"] = {
  box: "0 0 60 60",
  body: `<path d="M30 56 V20 M30 46 Q18 42 16 32 M30 46 Q42 42 44 32" fill="none" stroke="#c98a18" stroke-width="4" stroke-linecap="round"/><g fill="#ffc02e" stroke="#d98a13" stroke-width="1.5"><ellipse cx="30" cy="9" rx="5" ry="7"/><ellipse cx="22" cy="18" rx="5" ry="7" transform="rotate(-28 22 18)"/><ellipse cx="38" cy="18" rx="5" ry="7" transform="rotate(28 38 18)"/><ellipse cx="22" cy="30" rx="5" ry="7" transform="rotate(-28 22 30)"/><ellipse cx="38" cy="30" rx="5" ry="7" transform="rotate(28 38 30)"/></g>`,
};
art["good-4"] = {
  box: "0 0 60 60",
  body: `<path d="M6 48 L14 24 L28 12 L44 18 L54 38 L50 50 Z" fill="#7d89a6"/><path d="M14 24 L28 12 L34 28 L20 36 Z" fill="#c9d3e6"/><path d="M28 12 L44 18 L34 28 Z" fill="#a9b5cf"/><path d="M34 28 L44 18 L54 38 L40 42 Z" fill="#8f9bb8"/>`,
};
/** 육각 땅 (뾰족한 쪽이 위). 앞의 다섯은 자원 순서, 여섯째는 모래밭. */
const hexagon = (inset: number) => {
  const [w, h, q] = [87 - inset, 100 - inset * 1.15, 50 - inset * 0.58];
  return `M87 ${100 - h} L${87 + w} ${100 - q} V${100 + q} L87 ${100 + h} L${87 - w} ${100 + q} V${100 - q} Z`;
};
const lands: [string, string, string, string][] = [
  [
    "land-0",
    "#7fcf7a",
    "#4fa85c",
    `${tree(38, 66, 13)}${tree(136, 66, 13)}${tree(62, 46, 12)}${tree(112, 46, 12)}${tree(40, 150, 11)}${tree(134, 150, 11)}`,
  ],
  [
    "land-1",
    "#f2a07c",
    "#d9714e",
    `<path d="M22 74 Q44 34 66 74 Z M108 74 Q130 34 152 74 Z" fill="#c25a3c"/><path d="M58 60 Q87 16 116 60 Z" fill="#e8835f"/>`,
  ],
  [
    "land-2",
    "#c4ec8e",
    "#93cf62",
    `${put("good-2", 87, 42, 0.72)}${put("good-2", 42, 72, 0.5)}${put("good-2", 132, 72, 0.5)}`,
  ],
  [
    "land-3",
    "#ffe28a",
    "#f2bb45",
    `${put("good-3", 87, 42, 0.72)}${put("good-3", 44, 70, 0.62)}${put("good-3", 130, 70, 0.62)}`,
  ],
  [
    "land-4",
    "#c3cce0",
    "#8d9ab8",
    `<path d="M20 78 L48 36 L76 78 Z M98 78 L126 36 L154 78 Z" fill="#6f7c9c"/><path d="M48 36 L57 50 L48 56 L39 50 Z M126 36 L135 50 L126 56 L117 50 Z" fill="#ffffff"/><path d="M54 62 L87 16 L120 62 Z" fill="#7d8aab"/><path d="M87 16 L99 33 L87 41 L75 33 Z" fill="#ffffff"/>`,
  ],
  [
    "land-5",
    "#ffefc4",
    "#f0d394",
    `<path d="M34 76 q14 -10 28 0 M112 76 q14 -10 28 0 M56 150 q14 -10 28 0 M94 160 q12 -8 24 0" fill="none" stroke="#d9b467" stroke-width="5" stroke-linecap="round"/><path d="M87 66 V34 M87 54 q-14 0 -14 -12 M87 48 q14 0 14 -12" fill="none" stroke="#6fbf6a" stroke-width="9" stroke-linecap="round"/>`,
  ],
];
for (const [id, top, bottom, body] of lands) {
  const [defs, fill] = shade(top, bottom);
  art[id] = {
    box: "0 0 174 200",
    body: `${defs}<path d="${hexagon(0)}" fill="#fff3d6"/><path d="${hexagon(5)}" fill="${fill}"/>${body}`,
  };
}
art.raccoon = {
  box: "0 0 100 100",
  body: `<circle cx="24" cy="26" r="14" fill="#6b6478"/><circle cx="76" cy="26" r="14" fill="#6b6478"/><circle cx="24" cy="27" r="7" fill="#cfc6d8"/><circle cx="76" cy="27" r="7" fill="#cfc6d8"/><ellipse cx="50" cy="54" rx="42" ry="37" fill="#5b5468"/><ellipse cx="50" cy="51" rx="40" ry="35" fill="#a79fb5"/><path d="M12 50 Q30 34 50 50 Q70 34 88 50 Q80 72 62 64 Q50 56 38 64 Q20 72 12 50 Z" fill="#4a4358"/><ellipse cx="50" cy="70" rx="17" ry="13" fill="#f3eef8"/><circle cx="33" cy="52" r="7" fill="#ffffff"/><circle cx="67" cy="52" r="7" fill="#ffffff"/><circle cx="34" cy="53" r="4" fill="${ink}"/><circle cx="66" cy="53" r="4" fill="${ink}"/><ellipse cx="50" cy="65" rx="5" ry="4" fill="${ink}"/><path d="M43 73 Q50 79 57 73" fill="none" stroke="${ink}" stroke-width="3" stroke-linecap="round"/>`,
};

// ───────── 모퉁이 블록 ─────────

art.block = {
  box: "0 0 40 40",
  body: `<rect x="1" y="1" width="38" height="38" rx="7" fill="{d}"/><rect x="1" y="1" width="38" height="34" rx="7" fill="{c}"/><rect x="7" y="6" width="26" height="9" rx="4.5" fill="{l}"/>`,
};

// ───────── 로비의 게임 그림 ─────────

/** 7 · 8 처럼 글자 대신 쓰는 두꺼운 획. */
const digit = (d: string, x: number, y: number, s: number, c: string) =>
  `<path d="${d}" transform="translate(${x} ${y}) scale(${s})" fill="none" stroke="${c}" stroke-width="5" stroke-linecap="round" stroke-linejoin="round"/>`;
const seven = "M-7 -10 H7 L-2 11";
const eight = "M0 -1 A5.5 5 0 1 1 0.1 -1 A6.5 6 0 1 1 0 -1";

const icon = (id: string, top: string, bottom: string, body: string) => {
  const [d, f] = shade(top, bottom);
  art[`icon-${id}`] = {
    box: "0 0 120 120",
    body: `${d}<rect width="120" height="120" rx="28" fill="${f}"/><circle cx="22" cy="24" r="12" fill="#ffffff" fill-opacity="0.25"/><circle cx="101" cy="98" r="18" fill="#ffffff" fill-opacity="0.18"/>${body}`,
  };
};
const red: [string, string, string] = ["#ff5d6e", "#ff8a96", "#c93a4d"];
const blue: [string, string, string] = ["#4a94f7", "#7cb4ff", "#2c69c0"];
const gold: [string, string, string] = ["#ffc02e", "#ffd974", "#d98a13"];
const green: [string, string, string] = ["#46bf72", "#7fdc9d", "#2c8f50"];
icon(
  "tile-rummy",
  "#c9f7de",
  "#6fd0ad",
  `${put("rummy-tile", 36, 66, 0.8, -12, red)}${digit(seven, 34, 58, 1.1, "#ff5d6e")}${put("rummy-tile", 84, 66, 0.8, 12, blue)}${digit(eight, 86, 58, 1.1, "#4a94f7")}${put("rummy-joker", 60, 52, 0.95)}`,
);
icon(
  "fruit-bell",
  "#ffe9b8",
  "#ffb27d",
  `${put("fruit-0", 27, 36, 0.62, -14)}${put("fruit-3", 94, 36, 0.62, 12)}${put("bell-happy", 60, 73, 0.74)}`,
);
icon(
  "gem-merchant",
  "#e6d6ff",
  "#a98bf0",
  `${put("gem-3", 30, 48, 0.85, -14)}${put("gem-2", 91, 48, 0.8, 12)}${put("gem-0", 60, 66, 1.45)}${face(60, 60, 1.05, "happy")}${put("coin", 31, 90, 0.6)}${put("coin", 90, 91, 0.6)}`,
);
icon(
  "secret-code",
  "#aebcff",
  "#6a70d8",
  `${put("code-black", 41, 62, 0.72, -8)}${put("code-white-open", 80, 62, 0.72, 8)}${digit("M-6 -7 Q-6 -13 0 -13 Q7 -13 7 -7 Q7 -2 0 1 V4 M0 11 V11.5", 43, 72, 0.9, "#ffffff")}${digit("M4 11 V-11 L-8 4 H9", 77, 74, 0.9, ink)}`,
);
icon(
  "color-cards",
  "#ffd6e6",
  "#ff8fb4",
  `${put("card-base", 34, 64, 0.62, -18, gold)}${put("card-base", 86, 64, 0.62, 18, green)}${put("card-wild", 60, 58, 0.72)}`,
);
icon(
  "plane-spin",
  "#cdf0ff",
  "#6cc3f2",
  `${put("cloud", 34, 88, 0.42)}${put("cloud", 92, 32, 0.36)}<path d="M18 74 Q36 100 70 92" fill="none" stroke="#ffffff" stroke-width="4" stroke-linecap="round" stroke-dasharray="1 9"/>${put("plane", 62, 54, 1.35, -20)}${put("coin", 96, 88, 0.58)}`,
);
icon(
  "bug-chase",
  "#e6f9bd",
  "#97d36b",
  `${put("tool-2", 30, 62, 0.95, -78)}${put("tool-0", 92, 62, 0.95, -100)}${put("bug", 61, 62, 1.35)}`,
);
icon(
  "dice-casino",
  "#cdb2ff",
  "#7a52d1",
  `${put("coin", 26, 36, 0.62)}${put("coin", 95, 30, 0.5)}${put("die-5", 82, 78, 0.5, 14, blue)}${put("die-1-white", 44, 62, 0.6, -10)}`,
);
icon(
  "wild-shootout",
  "#ffe6ad",
  "#f5a562",
  `<path d="M13 104 V72 q0 -8 6 -8 q6 0 6 8 v10 h6 v-6 q0 -4 4 -4 q4 0 4 4 v12 q0 5 -6 5 h-8 v11 z" fill="#6fbf6a"/>${put("fox-idle", 66, 72, 0.82)}${put("hat", 66, 36, 0.8)}`,
);
icon(
  "castle-roads",
  "#d5f5ff",
  "#8fd98a",
  `<path d="M8 112 Q40 104 52 84" fill="none" stroke="#ffeec9" stroke-width="13" stroke-linecap="round"/><path d="M30 88 V38 h10 v8 h9 v-8 h12 v8 h9 v-8 h12 v8 h9 v42 q0 4 -4 4 H34 q-4 0 -4 -4 z" fill="#fff0d8"/><path d="M30 88 V38 h10 v8 h9 v-8 h12 v8 h9 v-8 h12 v8 h9 v42 q0 4 -4 4 H34 q-4 0 -4 -4 z" fill="none" stroke="#d99a63" stroke-width="3"/><path d="M61 38 V14 L82 21 L61 28" fill="#ff5d6e" stroke="#c93a4d" stroke-width="2.5" stroke-linejoin="round"/>${face(60, 65, 1.15, "happy")}${tree(101, 92, 10)}`,
);
icon(
  "chess",
  "#dfe6ff",
  "#8b9df0",
  `<path d="M14 84 L60 66 L106 84 L60 104 Z" fill="#5d6bc4"/><path d="M37 75 L60 84 L83 75 L60 66 Z M14 84 L37 93 L60 84 L37 75 Z M60 84 L83 93 L106 84 L83 75 Z M37 93 L60 104 L83 93 L60 84 Z" fill="#fff6e6" fill-opacity="0.55"/>${put("chess-n", 39, 56, 0.62, -6, ["#fff6e6", "#ffffff", "#b58a5a"])}${put("chess-q", 79, 58, 0.64, 6, ["#6b5a8e", "#8d7db0", "#3c2f5c"])}`,
);
icon(
  "janggi",
  "#ffeccb",
  "#eeb469",
  `<path d="M16 34 H104 M16 88 H104 M34 16 V104 M88 16 V104 M34 34 L88 88 M88 34 L34 88" stroke="#a8652d" stroke-opacity="0.45" stroke-width="3" stroke-linecap="round"/>${put("janggi-piece", 42, 48, 0.62, -8, ["#1f8a6d", "#1f8a6d", "#1f8a6d"])}${face(42, 45, 0.95, "happy")}${put("janggi-piece", 80, 76, 0.56, 10, red)}${face(80, 73, 0.85)}`,
);
icon(
  "go",
  "#ffe7ae",
  "#e9b45f",
  `<path d="M12 34 H108 M12 60 H108 M12 86 H108 M34 12 V108 M60 12 V108 M86 12 V108" stroke="#8a5a26" stroke-opacity="0.6" stroke-width="3" stroke-linecap="round"/>${put("go-w", 77, 45, 0.86)}${face(77, 44, 0.85, "happy")}${put("go-b", 43, 73, 0.98)}${face(43, 72, 0.95, "idle", "#ffffff")}`,
);
icon(
  "sudoku",
  "#d4f6f0",
  "#6cc9c3",
  `<rect x="20" y="24" width="80" height="80" rx="13" fill="#2f8f8a"/><rect x="20" y="20" width="80" height="80" rx="13" fill="#ffffff"/><rect x="46" y="46" width="28" height="28" fill="#fff1c2"/><path d="M46 24 V96 M74 24 V96 M24 46 H96 M24 74 H96" stroke="#2f8f8a" stroke-width="3.5" stroke-linecap="round"/>${digit(seven, 33, 34, 0.75, "#ff5d6e")}${digit(eight, 87, 87, 0.8, "#4a94f7")}${digit("M-3 -7 L1 -11 V11", 87, 34, 0.75, "#46bf72")}${digit("M4 11 V-11 L-8 4 H9", 33, 87, 0.7, "#9a62e6")}${face(60, 58, 0.8, "happy")}`,
);
icon(
  "parking-escape",
  "#dbe4f5",
  "#8fa3cf",
  `<path d="M8 36 H112 M8 84 H112" stroke="#ffffff" stroke-width="4" stroke-linecap="round" stroke-dasharray="12 10"/>${put("car-me", 50, 60, 0.44)}${put("car-2", 98, 48, 0.34, 90, blue)}${put("car-3", 56, 100, 0.26, 0, gold)}${put("car-2", 42, 22, 0.28, 0, green)}`,
);
icon(
  "world-estate",
  "#c9f0ff",
  "#5fb4ec",
  `<circle cx="60" cy="66" r="42" fill="#3f8fd6"/><circle cx="60" cy="63" r="42" fill="#7fd0ff"/><path d="M30 46 q14 -16 30 -8 q4 12 -10 16 q-4 12 -16 8 z M66 70 q18 -10 30 0 q-4 20 -20 22 q-10 -8 -10 -22 z M28 78 q10 -4 14 6 q-2 8 -6 10 q-8 -6 -8 -16 z" fill="#7fce53"/>${put("house-3", 86, 38, 0.42, 8, red)}${put("house-1", 34, 38, 0.34, -8, gold)}${face(60, 66, 1.05, "happy")}`,
);
icon(
  "island-village",
  "#aee9ff",
  "#4fb6e8",
  `${put("land-3", 39, 46, 0.3)}${put("land-0", 81, 46, 0.3)}${put("land-2", 60, 83, 0.3)}${put("house-1", 60, 56, 0.36, 0, red)}${put("house-2", 90, 84, 0.3, 0, blue)}${put("raccoon", 30, 88, 0.3)}`,
);
icon(
  "corner-blocks",
  "#f0e2ff",
  "#b79af0",
  `<g>${(
    [
      [0, 0, red],
      [1, 0, red],
      [1, 1, red],
      [2, 2, red],
      [3, 2, red],
      [3, 0, blue],
      [2, 1, gold],
      [0, 2, green],
      [0, 3, green],
      [1, 3, green],
    ] as [number, number, [string, string, string]][]
  )
    .map(([x, y, c]) => put("block", 30 + x * 20, 30 + y * 20, 0.5, 0, c))
    .join("")}</g>`,
);
icon(
  "pinball-draw",
  "#ffd9f0",
  "#ff8cc0",
  `${put("pin", 24, 56, 0.42)}${put("pin", 96, 56, 0.42)}${put("mushroom", 32, 88, 0.42)}${put("mushroom", 90, 90, 0.36)}<path d="M66 12 Q44 18 52 34" fill="none" stroke="#ffffff" stroke-width="5" stroke-linecap="round" stroke-dasharray="1 10"/><circle cx="61" cy="59" r="27" fill="#ffffff"/><circle cx="61" cy="59" r="24" fill="#ffe08a"/>${put("cat-happy", 61, 57, 0.46)}`,
);
icon(
  "ladder-draw",
  "#fff0b8",
  "#ffbe5c",
  `<g stroke="#a8652d" stroke-width="13" stroke-linecap="round"><path d="M34 24 V100 M86 24 V100 M34 44 H86 M34 84 H86"/></g><g stroke="#e8a45c" stroke-width="8" stroke-linecap="round"><path d="M34 23 V99 M86 23 V99 M34 43 H86 M34 83 H86"/></g>${put("chick-happy", 60, 58, 0.5)}${put("star", 96, 98, 0.32)}`,
);

export const drawings: Readonly<Record<string, Drawing>> = art;

/** 게임마다 다른 배경 (위 · 아래 색). */
export const themes: Record<string, [string, string]> = {
  lobby: ["#8fdcff", "#e2f8ff"],
  "tile-rummy": ["#a9ecd0", "#5cc4a0"],
  "fruit-bell": ["#ffe0a3", "#ffa873"],
  "gem-merchant": ["#d6c2ff", "#957bea"],
  "secret-code": ["#a9b8ff", "#6067cf"],
  "color-cards": ["#ffc9de", "#ff86ad"],
  "plane-spin": ["#bfeaff", "#62bdf0"],
  "bug-chase": ["#dcf6ae", "#8acb60"],
  "dice-casino": ["#b897fa", "#6b46c4"],
  "wild-shootout": ["#ffdf9c", "#f39a55"],
  "castle-roads": ["#c2edff", "#7dcfa0"],
  chess: ["#c9d4ff", "#7f90e6"],
  janggi: ["#ffe6bd", "#e6a75c"],
  go: ["#fff0c2", "#e3b265"],
  sudoku: ["#c8f3ec", "#62c2bc"],
  "parking-escape": ["#d3def2", "#8a9fce"],
  "world-estate": ["#c9f0ff", "#62b6ea"],
  "island-village": ["#a9e4fb", "#4aaede"],
  "corner-blocks": ["#e9dbff", "#ab8cec"],
  "pinball-draw": ["#ffd3ec", "#f583bd"],
  "ladder-draw": ["#ffeeb0", "#ffb552"],
};

const channel = (hex: string, at: number) => Number.parseInt(hex.slice(at, at + 2), 16);
/** 색을 흰색(양수) · 검정(음수) 쪽으로 옮긴다. */
export function tint(hex: string, by: number) {
  const to = by > 0 ? 255 : 30;
  const mix = [1, 3, 5].map((at) =>
    Math.round(channel(hex, at) + (to - channel(hex, at)) * Math.abs(by))
      .toString(16)
      .padStart(2, "0"),
  );
  return `#${mix.join("")}`;
}

export function paint(body: string, color?: string) {
  if (!color) return body;
  return body
    .replaceAll("{c}", color)
    .replaceAll("{l}", tint(color, 0.35))
    .replaceAll("{d}", tint(color, -0.3));
}
