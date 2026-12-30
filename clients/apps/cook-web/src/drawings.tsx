/** 모두 직접 그린 그림 (100×100). 재료는 재료답게, 요리는 접시에 담겨 웃는 얼굴로. */
import type { ReactNode } from "react";
import { Face, ink } from "./Face";
import { tools } from "./game";

const Plate = ({ y = 78, color = "#fff" }: { y?: number; color?: string }) => (
  <>
    <ellipse cx="50" cy={y + 4} rx="43" ry="13" fill="#b9cfd6" />
    <ellipse cx="50" cy={y} rx="43" ry="13" fill={color} />
    <ellipse cx="50" cy={y} rx="31" ry="8" fill="#e3eef1" />
  </>
);

/** 앞에서 본 그릇. 담긴 것은 y 52 위에 그린다. */
const Bowl = ({ color, dark }: { color: string; dark: string }) => (
  <>
    <path d="M10 52h80q0 38-40 38T10 52Z" fill={color} />
    <path d="M22 76q10 14 28 14t28-14q-12 7-28 7t-28-7Z" fill={dark} />
    <path
      d="M18 60q2 9 8 14"
      fill="none"
      stroke="#fff"
      strokeWidth="4"
      strokeLinecap="round"
      opacity=".55"
    />
  </>
);

const Steam = ({ y = 0 }: { y?: number }) => (
  <path
    d={`M36 ${y + 22}q-6-6 0-11t0-9M54 ${y + 20}q-6-6 0-11t0-9M70 ${y + 22}q-6-6 0-11t0-9`}
    fill="none"
    stroke="#fff"
    strokeWidth="4"
    strokeLinecap="round"
    opacity=".9"
  />
);

const Strawberry = ({ x, y, s = 1 }: { x: number; y: number; s?: number }) => (
  <g transform={`translate(${x} ${y}) scale(${s})`}>
    <path
      d="M0 30C-16 22-26 6-22-8-18-18-6-18 0-14 6-18 18-18 22-8 26 6 16 22 0 30Z"
      fill="#f0364a"
    />
    <path d="M-16-9q-3 8 1 16" fill="none" stroke="#ff8f98" strokeWidth="4" strokeLinecap="round" />
    <path d="M0-12-14-20-8-12-18-8-6-7 0 0 6-7 18-8 8-12 14-20Z" fill="#4fae3e" />
    <path d="M0-13q0-8 5-11" fill="none" stroke="#3b8a30" strokeWidth="4" strokeLinecap="round" />
    <g fill="#ffe08a">
      <ellipse cx="-8" cy="5" rx="1.6" ry="2.4" />
      <ellipse cx="8" cy="5" rx="1.6" ry="2.4" />
      <ellipse cx="0" cy="12" rx="1.6" ry="2.4" />
      <ellipse cx="-7" cy="17" rx="1.6" ry="2.4" />
      <ellipse cx="8" cy="17" rx="1.6" ry="2.4" />
    </g>
  </g>
);

const grains = [0, 1, 2, 3];
const Ear = ({ color, dark }: { color: string; dark: string }) => (
  <>
    <path d="M50 94V20" stroke={dark} strokeWidth="5" strokeLinecap="round" />
    {grains.map((i) => (
      <g key={i} fill={color} stroke={dark} strokeWidth="2">
        <ellipse
          cx="38"
          cy={62 - i * 12}
          rx="7"
          ry="11"
          transform={`rotate(-32 38 ${62 - i * 12})`}
        />
        <ellipse
          cx="62"
          cy={62 - i * 12}
          rx="7"
          ry="11"
          transform={`rotate(32 62 ${62 - i * 12})`}
        />
      </g>
    ))}
    <ellipse cx="50" cy="15" rx="7" ry="11" fill={color} stroke={dark} strokeWidth="2" />
    <path d="M50 90q-18-2-24-16 18 0 24 16Z" fill="#7dbb4b" />
  </>
);

const Carrot = ({ x, y, r = 11 }: { x: number; y: number; r?: number }) => (
  <>
    <circle cx={x} cy={y + 2} r={r} fill="#d9661a" />
    <circle cx={x} cy={y} r={r} fill="#ff8c33" />
    <circle cx={x} cy={y} r={r * 0.4} fill="#ffb46b" />
  </>
);
const Cucumber = ({ x, y, r = 11 }: { x: number; y: number; r?: number }) => (
  <>
    <circle cx={x} cy={y + 2} r={r} fill="#2f7a35" />
    <circle cx={x} cy={y} r={r} fill="#4c9f45" />
    <circle cx={x} cy={y} r={r * 0.76} fill="#d6efb0" />
    <circle cx={x} cy={y} r={r * 0.28} fill="#a9d67d" />
  </>
);
const Leaf = ({ x, y, turn = 0, s = 1 }: { x: number; y: number; turn?: number; s?: number }) => (
  <g transform={`translate(${x} ${y}) rotate(${turn}) scale(${s})`}>
    <path
      d="M0 26Q-10 24-14 14-22 10-18 0-24-8-14-14-12-26 0-24 12-26 14-14 24-8 18 0 22 10 14 14 10 24 0 26Z"
      fill="#62b84a"
    />
    <path
      d="M0 26V-12M0 8l-9-8M0 8l9-8M0-3l-6-6M0-3l6-6"
      fill="none"
      stroke="#c9eea0"
      strokeWidth="3"
      strokeLinecap="round"
    />
  </g>
);

const Roll = ({ x, y }: { x: number; y: number }) => (
  <g transform={`translate(${x} ${y})`}>
    <circle cy="3" r="19" fill="#12251f" />
    <circle r="19" fill="#23443a" />
    <circle r="14.5" fill="#fff" />
    <circle cx="-4" cy="-3" r="4.5" fill="#ffc933" />
    <circle cx="4.5" cy="-3" r="4.5" fill="#ff8c33" />
    <circle cy="5" r="4.5" fill="#58ad48" />
  </g>
);

const Noodles = ({ color, dark }: { color: string; dark: string }) => (
  <>
    <path d="M12 54q-2-22 18-22 20-12 40 0 20 0 18 22Z" fill={color} />
    <path
      d="M20 48q8-12 20-6t20 0 20 6M28 38q10-8 22-2t22 2"
      fill="none"
      stroke={dark}
      strokeWidth="3.5"
      strokeLinecap="round"
    />
  </>
);

const art: Record<string, ReactNode> = {
  // ───────── 밀 ─────────
  wheat1: <Ear color="#f7c548" dark="#cf8f1d" />,
  wheat2: (
    <>
      <ellipse cx="50" cy="88" rx="42" ry="8" fill="#fff" />
      <path d="M24 26h52q10 30 6 60-32 8-64 0-4-30 6-60Z" fill="#e9d3ae" />
      <path d="M68 26h8q10 30 6 60l-12 3q4-32-2-63Z" fill="#d1b283" />
      <path d="M22 27q-4-14 8-12 4-9 12-3 8-8 16 0 8-6 12 3 12-2 8 12Z" fill="#fff" />
      <circle cx="48" cy="58" r="17" fill="#fff" />
      <path
        d="M48 70V47M48 66q-8-1-9-8 8 0 9 8Zm0 0q8-1 9-8-8 0-9 8Zm0-9q-7-1-8-8 7 0 8 8Zm0 0q7-1 8-8-7 0-8 8Z"
        fill="#e0a32c"
        stroke="#e0a32c"
        strokeWidth="1.5"
      />
    </>
  ),
  wheat3: (
    <>
      <path d="M16 52q-2-34 34-34t34 34Z" fill="#f8dfae" />
      <path
        d="M28 38q6-11 18-12"
        fill="none"
        stroke="#fff5da"
        strokeWidth="6"
        strokeLinecap="round"
      />
      <path
        d="M58 30q8 4 10 12"
        fill="none"
        stroke="#e2bd7b"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <Bowl color="#ff7a59" dark="#d9553a" />
    </>
  ),
  wheat4: (
    <>
      <Plate />
      <path d="M22 80V46Q8 38 16 24 24 12 50 12t34 12q8 14-6 22v34Z" fill="#b9691f" />
      <path d="M28 75V43Q16 36 22 27q7-9 28-9t28 9q6 9-6 16v32Z" fill="#ffe2a8" />
      <Face y={48} s={1.1} />
    </>
  ),
  wheat5: (
    <>
      <Plate />
      <path
        d="M12 72 50 14l38 58Z"
        fill="#ffe6b5"
        stroke="#c9802f"
        strokeWidth="5"
        strokeLinejoin="round"
      />
      <path
        d="M8 74q7 9 14 1 7 9 14 1 7 9 14 1 7 9 14 1 7 9 14 0 7 9 14-2l-2-6H10Z"
        fill="#62b84a"
      />
      <rect x="11" y="64" width="78" height="7" rx="3" fill="#f0453c" />
      <rect x="9" y="80" width="82" height="9" rx="4.5" fill="#e9b264" />
      <Face y={48} s={0.95} />
    </>
  ),
  wheat6: (
    <>
      <circle cx="50" cy="54" r="43" fill="#b9691f" />
      <circle cx="50" cy="51" r="43" fill="#eda54a" />
      <circle cx="50" cy="51" r="35" fill="#ffd45c" />
      <g fill="#e23c35">
        <circle cx="32" cy="32" r="8" />
        <circle cx="64" cy="27" r="8" />
        <circle cx="77" cy="52" r="7" />
        <circle cx="24" cy="60" r="7" />
        <circle cx="42" cy="77" r="7" />
        <circle cx="66" cy="73" r="8" />
      </g>
      <path
        d="M47 24q-7-8 2-10 6 5-2 10ZM80 36q-9-1-6-9 9 0 6 9ZM28 76q-8-3-3-9 8 2 3 9Z"
        fill="#3f9a3b"
      />
      <Face y={50} s={1.15} />
    </>
  ),
  // ───────── 쌀 ─────────
  rice1: (
    <>
      <path
        d="M30 94Q26 40 50 20 70 6 82 34"
        fill="none"
        stroke="#6c9c35"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <path d="M30 92Q10 74 12 46q18 14 18 46Z" fill="#8cc152" />
      <path d="M31 92q6-28 26-34-2 24-26 34Z" fill="#74ad3f" />
      {[
        [48, 30, 20],
        [58, 25, 5],
        [68, 26, -5],
        [77, 33, -10],
        [83, 45, -8],
        [54, 42, 15],
        [66, 42, 0],
        [75, 52, -5],
        [84, 61, -5],
        [62, 56, 5],
      ].map(([x, y, turn]) => (
        <ellipse
          key={`${x}-${y}`}
          cx={x}
          cy={y}
          rx="5"
          ry="8.5"
          fill="#e9d158"
          stroke="#b39a26"
          strokeWidth="2"
          transform={`rotate(${turn} ${x} ${y})`}
        />
      ))}
    </>
  ),
  rice2: (
    <>
      <path d="M14 52q8-26 36-28 28 2 36 28Z" fill="#fff" />
      <g fill="#cfdde2">
        {[
          [34, 40],
          [46, 32],
          [58, 38],
          [68, 45],
          [46, 46],
          [26, 48],
          [57, 48],
        ].map(([x, y]) => (
          <ellipse
            key={x}
            cx={x}
            cy={y}
            rx="4.5"
            ry="2.5"
            transform={`rotate(${(x ?? 0) * 7} ${x} ${y})`}
          />
        ))}
      </g>
      <Bowl color="#c98a4b" dark="#9c6330" />
      <path d="M12 60h76" stroke="#9c6330" strokeWidth="3" />
    </>
  ),
  rice3: (
    <>
      <Steam />
      <path d="M14 54q-2-12 10-14 2-12 14-10 10-9 22 0 14-3 16 10 12 2 10 14Z" fill="#fff" />
      <path
        d="M30 44l5 2M46 38l5-2M60 45l5-1M42 48l4 1"
        stroke="#c4d5db"
        strokeWidth="3"
        strokeLinecap="round"
      />
      <Bowl color="#3f8fd6" dark="#2a6cab" />
    </>
  ),
  rice4: (
    <>
      <Plate />
      <path
        d="M50 12q9 0 14 9l22 42q7 17-10 18H24Q7 80 14 63l22-42q5-9 14-9Z"
        fill="#fff"
        stroke="#cfdde2"
        strokeWidth="3"
      />
      <path d="M33 60h34v21H33Z" fill="#23443a" />
      <Face y={44} s={1.05} />
    </>
  ),
  rice5: (
    <>
      <Plate y={76} />
      <Roll x={50} y={30} />
      <Roll x={29} y={60} />
      <Roll x={71} y={60} />
      <Face y={49} s={0.85} />
    </>
  ),
  rice6: (
    <>
      <rect x="6" y="74" width="88" height="10" rx="4" fill="#c98a4b" />
      <path d="M16 84h12v8H16ZM72 84h12v8H72Z" fill="#9c6330" />
      <rect x="10" y="50" width="42" height="25" rx="12" fill="#fff" />
      <path d="M7 54Q8 34 30 34t25 20q-10 6-24 5T7 54Z" fill="#ff8a5c" />
      <path
        d="M18 40l-4 15M29 37l-4 20M41 39l-3 19"
        stroke="#ffd0b8"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <rect x="53" y="50" width="38" height="25" rx="12" fill="#fff" />
      <rect x="51" y="35" width="42" height="21" rx="7" fill="#ffd04a" />
      <rect x="66" y="34" width="11" height="42" fill="#23443a" />
      <circle cx="50" cy="22" r="13" fill="#23443a" />
      <circle cx="50" cy="20" r="11" fill="#ff5a3c" />
      <circle cx="46" cy="17" r="3" fill="#ffb09c" />
      <Face x={31} y={64} s={0.68} />
    </>
  ),
  // ───────── 채소 ─────────
  veg1: (
    <>
      <path d="M14 78q36-26 72 0 2 14-36 14T14 78Z" fill="#8a5a35" />
      <path
        d="M24 78q26-15 52 0"
        fill="none"
        stroke="#a9744a"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <path d="M50 74V44" stroke="#5aa53f" strokeWidth="6" strokeLinecap="round" />
      <path d="M50 48Q20 50 16 20q34-2 34 28Z" fill="#7ccc4f" />
      <path d="M50 44q0-32 34-32 2 32-34 32Z" fill="#5fb63d" />
      <path
        d="M26 28q14 4 22 18M74 22Q60 26 52 40"
        fill="none"
        stroke="#d3f2a4"
        strokeWidth="3"
        strokeLinecap="round"
      />
    </>
  ),
  veg2: (
    <>
      <Leaf x={32} y={48} turn={-28} s={1.4} />
      <Leaf x={68} y={48} turn={28} s={1.4} />
      <Leaf x={50} y={50} s={1.65} />
    </>
  ),
  veg3: (
    <>
      <rect x="6" y="30" width="88" height="54" rx="10" fill="#a86b35" />
      <rect x="6" y="26" width="88" height="54" rx="10" fill="#d79a5b" />
      <circle cx="83" cy="37" r="4" fill="#a86b35" />
      <Carrot x={28} y={44} r={13} />
      <Carrot x={44} y={60} r={13} />
      <Cucumber x={56} y={42} r={13} />
      <Cucumber x={72} y={61} r={13} />
      <path
        d="M16 66q8 6 16 4"
        stroke="#7ccc4f"
        strokeWidth="5"
        strokeLinecap="round"
        fill="none"
      />
    </>
  ),
  veg4: (
    <>
      <Leaf x={24} y={40} turn={-35} />
      <Leaf x={76} y={40} turn={35} />
      <Leaf x={50} y={32} s={1.1} />
      <circle cx="36" cy="44" r="12" fill="#f0453c" />
      <circle cx="32" cy="40" r="3" fill="#ff9c8f" />
      <Cucumber x={64} y={44} r={12} />
      <Bowl color="#ffd04a" dark="#dda11f" />
      <Face y={65} s={1.05} />
    </>
  ),
  veg5: (
    <>
      <Steam />
      <path d="M82 60 98 46" stroke="#6b4a3a" strokeWidth="9" strokeLinecap="round" />
      <Leaf x={24} y={46} turn={-50} s={0.75} />
      <Leaf x={62} y={40} turn={20} s={0.75} />
      <Carrot x={40} y={44} r={10} />
      <Carrot x={74} y={50} r={9} />
      <path
        d="M46 52q4-14 16-10"
        stroke="#fff3c4"
        strokeWidth="6"
        strokeLinecap="round"
        fill="none"
      />
      <path d="M6 54h82q-2 34-41 34T6 54Z" fill="#4a5a66" />
      <path d="M18 78q10 10 29 10t29-10q-12 5-29 5t-29-5Z" fill="#33404a" />
      <g transform="translate(47 68)">
        <circle r="17" fill="#6d808e" opacity=".5" />
      </g>
      <Face x={47} y={66} s={1.05} />
    </>
  ),
  veg6: (
    <>
      <circle cx="50" cy="55" r="44" fill="#2b2f36" />
      <circle cx="50" cy="51" r="44" fill="#4b525d" />
      <circle cx="50" cy="51" r="36" fill="#fff" />
      <path d="M50 51V15a36 36 0 0 1 31 18Z" fill="#ff8c33" />
      <path d="M50 51 81 33a36 36 0 0 1 0 36Z" fill="#5fb63d" />
      <path d="M50 51l31 18a36 36 0 0 1-31 18Z" fill="#a5673f" />
      <path d="M50 51v36a36 36 0 0 1-31-18Z" fill="#f4e6b4" />
      <path d="M50 51 19 69a36 36 0 0 1 0-36Z" fill="#2f7a45" />
      <path d="M50 51 19 33a36 36 0 0 1 31-18Z" fill="#e23c35" />
      <circle cx="50" cy="51" r="23" fill="#fff" />
      <circle cx="50" cy="51" r="17" fill="#ffc21f" />
      <Face y={50} s={0.78} />
    </>
  ),
  // ───────── 딸기 ─────────
  fruit1: <Strawberry x={50} y={46} s={1.65} />,
  fruit2: (
    <>
      {[
        [32, 42, -18],
        [68, 40, 16],
        [50, 66, 0],
      ].map(([x, y, turn]) => (
        <g key={x} transform={`translate(${x} ${y}) rotate(${turn}) scale(1.05)`}>
          <path
            d="M0 26C-14 18-23 5-19-7-15-16-5-15 0-11 5-15 15-16 19-7 23 5 14 18 0 26Z"
            fill="#f0364a"
          />
          <path
            d="M0 19C-9 13-15 4-13-4-10-10-4-9 0-6 4-9 10-10 13-4 15 4 9 13 0 19Z"
            fill="#ffc4c4"
          />
          <path d="M0 12C-4 8-6 4-5 0-3-3-1-2 0 0 1-2 3-3 5 0 6 4 4 8 0 12Z" fill="#fff" />
          <path d="M-10-14 0-8 10-14 4-17 0-14-4-17Z" fill="#4fae3e" />
        </g>
      ))}
    </>
  ),
  fruit3: (
    <>
      <path d="M20 34q-6 4-6 14v32q0 12 12 12h48q12 0 12-12V48q0-10-6-14Z" fill="#d6203b" />
      <path d="M24 44v32" stroke="#ff8f98" strokeWidth="6" strokeLinecap="round" />
      <path d="M18 24h64v13H18Z" fill="#d9e8ec" />
      <path
        d="M14 30Q14 8 50 8t36 22q-6 8-12 0-6 8-12 0-6 8-12 0-6 8-12 0-6 8-12 0-6 8-12 0Z"
        fill="#fff"
      />
      <path
        d="M26 15v10M42 10v12M58 10v12M74 15v10"
        stroke="#ff7a86"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <rect x="33" y="48" width="42" height="32" rx="8" fill="#fff" />
      <Strawberry x={54} y={62} s={0.5} />
    </>
  ),
  fruit4: (
    <>
      <path
        d="M60 30 70 4h14"
        fill="none"
        stroke="#2aa7b5"
        strokeWidth="6"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      <path d="M22 24h56l-7 62q-1 7-9 7H38q-8 0-9-7Z" fill="#dff3f6" />
      <path d="M25 36q12-6 25 0t25 0l-6 48q-1 5-7 5H38q-6 0-7-5Z" fill="#ff5a6e" />
      <circle cx="40" cy="78" r="3" fill="#ffa3ad" />
      <circle cx="60" cy="74" r="4" fill="#ffa3ad" />
      <circle cx="42" cy="42" r="3" fill="#ffa3ad" />
      <Strawberry x={24} y={22} s={0.68} />
      <Face y={58} s={1.05} />
    </>
  ),
  fruit5: (
    <>
      <Plate y={80} />
      <path d="M12 46h76l-9 34q-29 9-58 0Z" fill="#dc9040" />
      <path
        d="M27 54l4 26M73 54l-4 26M39 86l-1-8M61 86l1-8"
        stroke="#b9691f"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <ellipse cx="50" cy="46" rx="41" ry="12" fill="#f3b765" />
      <ellipse cx="50" cy="44" rx="33" ry="8" fill="#fff3c4" />
      <Strawberry x={28} y={32} s={0.72} />
      <Strawberry x={72} y={32} s={0.72} />
      <Strawberry x={50} y={26} s={0.85} />
      <Face y={65} s={0.95} />
    </>
  ),
  fruit6: (
    <>
      <path d="M12 54Q10 40 24 38 24 20 42 20 50 8 60 20 78 20 77 38q13 2 11 16Z" fill="#f3fbff" />
      <path d="M34 26q8-10 17-8t16 6q8 8-1 13-5 2-7 9-4 6-7-1-3-7-9-4-10 2-9-15Z" fill="#f0364a" />
      <path
        d="M22 46l5 2M74 46l5-2M66 48l3 2"
        stroke="#b7dcea"
        strokeWidth="3"
        strokeLinecap="round"
      />
      <Strawberry x={50} y={14} s={0.62} />
      <Bowl color="#7fd0e6" dark="#4aa8c4" />
      <Face y={65} s={1.05} />
    </>
  ),
  // ───────── 달걀 ─────────
  egg1: (
    <>
      <path d="M50 10c18 0 32 28 32 48S68 92 50 92 18 78 18 58 32 10 50 10Z" fill="#f3c193" />
      <path d="M74 38q8 14 8 22 0 32-32 32-18 0-27-12 48 6 51-42Z" fill="#dea06b" />
      <path d="M34 36q5-11 12-14" stroke="#fff" strokeWidth="6" strokeLinecap="round" fill="none" />
    </>
  ),
  egg2: (
    <>
      <path
        d="M8 74q0-16 20-16 24-10 44 2 22 0 20 16-6 18-42 17T8 74Z"
        fill="#fff"
        stroke="#cfdde2"
        strokeWidth="3"
      />
      <circle cx="50" cy="72" r="15" fill="#ffb81c" />
      <circle cx="45" cy="67" r="4" fill="#ffe39a" />
      <path d="M8 44Q4 18 26 8q12 6 14 20l-8 4 4 8-10 2 0 8Z" fill="#f3c193" />
      <path d="M92 44Q96 18 74 8 62 14 60 28l8 4-4 8 10 2 0 8Z" fill="#dea06b" />
    </>
  ),
  egg3: (
    <>
      <ellipse cx="50" cy="52" rx="40" ry="13" fill="#ffc933" />
      <ellipse cx="42" cy="50" rx="17" ry="4" fill="#ffe48f" />
      <path d="M58 52 80 10" stroke="#7a8b96" strokeWidth="6" strokeLinecap="round" />
      <path
        d="M64 40q-16 2-14 14M64 40q4 6-2 14M64 40q-6 6-6 14"
        fill="none"
        stroke="#a9bac3"
        strokeWidth="3.5"
      />
      <Bowl color="#8ccfc0" dark="#5aa898" />
    </>
  ),
  egg4: (
    <>
      <Plate y={70} />
      <path
        d="M14 58Q6 34 32 32 44 14 64 26 90 22 88 48 98 72 70 74 52 86 36 76 14 80 14 58Z"
        fill="#fff"
        stroke="#d3e0e4"
        strokeWidth="3"
      />
      <circle cx="51" cy="52" r="21" fill="#f29d0c" />
      <circle cx="51" cy="50" r="21" fill="#ffc21f" />
      <path
        d="M38 42q3-7 10-8"
        stroke="#ffeaa8"
        strokeWidth="4"
        strokeLinecap="round"
        fill="none"
      />
      <Face x={51} y={51} s={0.95} />
    </>
  ),
  egg5: (
    <>
      <Plate />
      <path d="M22 34h48q18 0 18 20T70 74H22Z" fill="#f0a91b" />
      <path d="M22 32h48q16 0 18 14H26Z" fill="#ffd65c" />
      <ellipse cx="28" cy="53" rx="21" ry="22" fill="#ffd65c" />
      <path
        d="M28 66q-14 0-14-13t14-13 12 12-11 9-6-8 6-4"
        fill="none"
        stroke="#e39a12"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <g>
        <circle cx="58" cy="39" r="2.5" fill="#58ad48" />
        <circle cx="74" cy="41" r="2.5" fill="#ff7a2e" />
      </g>
      <Face x={68} y={56} s={0.85} />
    </>
  ),
  egg6: (
    <>
      <Plate y={74} />
      <path d="M8 66Q12 28 50 28t42 38q-10 14-42 14T8 66Z" fill="#f2b01e" />
      <path d="M10 60Q16 26 50 26t40 34q-14 12-40 12T10 60Z" fill="#ffd34d" />
      <path
        d="M24 40q8 10 14-2t13 0 13 0 13 2"
        fill="none"
        stroke="#e5342c"
        strokeWidth="7"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      <path d="M50 26V10" stroke="#c98a4b" strokeWidth="3" />
      <path d="M50 8h20l-5 6 5 6H50Z" fill="#ff5a4d" />
      <Face y={58} s={1.05} />
    </>
  ),
  // ───────── 우유 ─────────
  milk1: (
    <>
      <path
        d="M38 14h24v16q14 8 14 22v34q0 8-8 8H32q-8 0-8-8V52q0-14 14-22Z"
        fill="#fff"
        stroke="#c4d8de"
        strokeWidth="3"
      />
      <path d="M25 58h50v22H25Z" fill="#3f9fe0" />
      <path d="M50 61q8 7 0 15-8-8 0-15Z" fill="#fff" />
      <rect x="34" y="6" width="32" height="13" rx="5" fill="#ff5a4d" />
      <path d="M33 46q2-6 7-9" stroke="#dcecf0" strokeWidth="4" strokeLinecap="round" fill="none" />
    </>
  ),
  milk2: (
    <>
      <path
        d="M14 54q-2-14 14-16-2-14 14-14 2-14 14-16-2 10 6 16 12 2 10 14 16 2 14 16Z"
        fill="#fffaf0"
      />
      <path
        d="M28 40q20 8 44-2M42 26q10 5 21-1"
        fill="none"
        stroke="#ecd9bd"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <Bowl color="#f59ab5" dark="#d4708f" />
    </>
  ),
  milk3: (
    <>
      <path d="M8 50 70 20q20 6 22 30Z" fill="#ffe07a" />
      <path d="M8 50h84v32H8Z" fill="#ffc52e" />
      <g fill="#e09a10">
        <circle cx="28" cy="66" r="8" />
        <path d="M50 50a8 8 0 0 0 16 0Z" />
        <circle cx="74" cy="70" r="6" />
        <path d="M40 82a6 6 0 0 1 12 0Z" />
      </g>
      <ellipse cx="64" cy="37" rx="8" ry="4" fill="#f2b526" />
    </>
  ),
  milk4: (
    <>
      <Plate />
      <path d="M30 28h40l14 44q-34 14-68 0Z" fill="#ffd97a" />
      <path
        d="M30 28q20-9 40 0l5 16q-5 10-10 1-5 11-11 1-5 9-10 0-6 10-11-1-4 7-8-1Z"
        fill="#8d4317"
      />
      <ellipse cx="50" cy="27" rx="20" ry="6" fill="#b0602a" />
      <path d="M50 24q-12-4-4-10 4-6 12-1 8 6-2 10Z" fill="#fff" />
      <circle cx="52" cy="10" r="5" fill="#f0364a" />
      <Face y={61} s={1.05} />
    </>
  ),
  milk5: (
    <>
      <path d="M28 54h44L50 97Z" fill="#dc9040" />
      <path
        d="M38 56l18 27M52 56l10 17M62 56 44 83M48 56 38 73"
        stroke="#b9691f"
        strokeWidth="2.5"
      />
      <circle cx="36" cy="40" r="19" fill="#ff9db4" />
      <circle cx="65" cy="40" r="19" fill="#9fe0cc" />
      <circle cx="50" cy="24" r="19" fill="#fff5dc" />
      <path d="M18 48q6 12 13 6 8 9 18 2 10 8 18-2 9 6 16-6-8-8-32-8t-33 8Z" fill="#fff5dc" />
      <path d="M38 17q4-7 10-8" stroke="#fff" strokeWidth="4" strokeLinecap="round" fill="none" />
      <Face y={36} s={1.05} />
    </>
  ),
  milk6: (
    <>
      <Plate y={80} />
      <path d="M14 44h72v34q-36 14-72 0Z" fill="#ffe9c9" />
      <path d="M14 58q36 13 72 0v7q-36 13-72 0Z" fill="#ff8a9c" />
      <ellipse cx="50" cy="42" rx="36" ry="12" fill="#fff" />
      <path
        d="M14 42q0 14 7 14 6 0 6-6 2 14 9 12 5-1 5-8 3 13 10 12 7 0 7-11 3 10 9 8 6-1 6-10 13 2 13-11Z"
        fill="#fff"
      />
      <Strawberry x={28} y={31} s={0.55} />
      <Strawberry x={72} y={31} s={0.55} />
      <Strawberry x={50} y={24} s={0.75} />
      <Face y={74} s={0.8} />
    </>
  ),
  // ───────── 고기 ─────────
  meat1: (
    <>
      <path d="M14 58Q8 30 36 22 62 12 80 28 96 44 84 64 70 84 44 80 20 78 14 58Z" fill="#b92f3c" />
      <path d="M14 52Q8 26 36 18 62 8 80 24 96 40 84 58 70 78 44 74 20 72 14 52Z" fill="#f2606a" />
      <path
        d="M22 50Q18 32 38 26 60 18 74 30 84 42 76 54 64 68 46 66 28 64 22 50Z"
        fill="none"
        stroke="#ffd9d4"
        strokeWidth="6"
      />
      <circle cx="54" cy="44" r="11" fill="#fff" />
      <circle cx="54" cy="44" r="5" fill="#ffc9a8" />
    </>
  ),
  meat2: (
    <>
      <ellipse cx="50" cy="80" rx="42" ry="10" fill="#b9cfd6" />
      <ellipse cx="50" cy="77" rx="42" ry="10" fill="#fff" />
      <path
        d="M16 74Q12 54 28 52 26 34 44 36 52 20 66 34 82 34 78 52 92 56 84 74 50 86 16 74Z"
        fill="#e8505c"
      />
      <path
        d="M26 66q8-8 16 0M46 70q8-8 16 0M64 64q6-8 14-2M36 52q8-8 16 0M56 50q6-8 14 0"
        fill="none"
        stroke="#ffb3ae"
        strokeWidth="5"
        strokeLinecap="round"
      />
    </>
  ),
  meat3: (
    <>
      <path d="M12 54q4-24 24-22 8-16 24-6 20-4 20 14 12 4 8 16Z" fill="#9c4a26" />
      <path
        d="M22 48q10-12 20-2M44 38q10-10 20 0M56 50q10-8 20 0"
        fill="none"
        stroke="#e08a4c"
        strokeWidth="6"
        strokeLinecap="round"
      />
      <path
        d="M34 40l6-4M66 34l5 4M50 50l6 2"
        stroke="#7be06a"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <Bowl color="#5a6bc8" dark="#3c4a9c" />
    </>
  ),
  meat4: (
    <>
      <Plate />
      <rect x="14" y="34" width="72" height="42" rx="18" fill="#7a3518" />
      <rect x="14" y="30" width="72" height="42" rx="18" fill="#b4602f" />
      <path
        d="M26 38l10-4M44 36l10-4M62 38l10-4"
        stroke="#7a3518"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <path d="M40 28q-4-10 6-12 8 6 0 12ZM56 28q-2-10 8-10 4 8-2 12Z" fill="#5fb63d" />
      <Face y={52} s={1.1} />
    </>
  ),
  meat5: (
    <>
      <path d="M6 62h88q-2 24-44 24T6 62Z" fill="#33404a" />
      <ellipse cx="50" cy="62" rx="44" ry="12" fill="#56656f" />
      <path d="M12 52Q10 26 40 22 74 14 84 38 90 60 60 64 20 70 12 52Z" fill="#6d2c14" />
      <path d="M12 47Q10 21 40 17 74 9 84 33 90 55 60 59 20 65 12 47Z" fill="#a14d26" />
      <path
        d="M24 28l8 22M42 20l8 24M60 18l8 24"
        stroke="#6d2c14"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <rect x="56" y="12" width="15" height="12" rx="3" fill="#ffe07a" />
      <Face x={48} y={42} s={1.1} />
    </>
  ),
  meat6: (
    <>
      <Steam y={-2} />
      <path d="M14 54q4-20 20-18 14-12 32 0 18-2 20 18Z" fill="#8f3f1e" />
      <rect
        x="24"
        y="30"
        width="34"
        height="10"
        rx="5"
        fill="#fff1d8"
        transform="rotate(-16 40 35)"
      />
      <rect
        x="48"
        y="32"
        width="34"
        height="10"
        rx="5"
        fill="#fff1d8"
        transform="rotate(14 64 37)"
      />
      <Carrot x={32} y={48} r={7} />
      <circle cx="68" cy="50" r="7" fill="#c98a4b" />
      <path d="M8 50h84v8H8Z" fill="#2f353d" />
      <path d="M12 56h76q0 34-38 34T12 56Z" fill="#59626d" />
      <Face y={70} s={1.05} />
    </>
  ),
  // ───────── 생선 ─────────
  fish1: (
    <>
      <path d="M72 50 95 30q-4 20 0 40Z" fill="#2f86c4" />
      <path d="M6 52Q20 22 50 24 72 28 80 50 72 74 50 78 20 80 6 52Z" fill="#4fa9e2" />
      <path d="M8 56Q24 68 50 66 68 64 78 54 70 74 50 78 22 80 8 56Z" fill="#d9f0fb" />
      <path d="M40 25q12-14 26 5Z" fill="#2f86c4" />
      <path
        d="M36 34q10 16 0 34M50 42q6 8 0 16M62 42q5 8 0 14"
        fill="none"
        stroke="#2f86c4"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <circle cx="22" cy="46" r="6" fill="#fff" />
      <circle cx="21" cy="46" r="3.4" fill={ink} />
    </>
  ),
  fish2: (
    <>
      <path d="M10 66 34 22q34-8 56 14L72 78q-30 12-62-12Z" fill="#e2683f" />
      <path d="M10 60 34 18q34-8 56 14L72 72q-30 12-62-12Z" fill="#ff9a6b" />
      <path
        d="M26 60l16-38M42 66l18-46M58 68l18-42"
        stroke="#ffd9c4"
        strokeWidth="6"
        strokeLinecap="round"
      />
    </>
  ),
  fish3: (
    <>
      <path d="M50 96V6" stroke="#c98a4b" strokeWidth="5" strokeLinecap="round" />
      <path
        d="M18 18h58q12 0 12 9t-12 9H28q-8 0-8 7t8 7h48q12 0 12 9t-12 9H28q-8 0-8 6t8 6h46"
        fill="none"
        stroke="#c9842f"
        strokeWidth="15"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
      <path
        d="M18 17h58q12 0 12 9t-12 9H28q-8 0-8 7t8 7h48q12 0 12 9t-12 9H28q-8 0-8 6t8 6h46"
        fill="none"
        stroke="#f2c078"
        strokeWidth="10"
        strokeLinecap="round"
        strokeLinejoin="round"
      />
    </>
  ),
  fish4: (
    <>
      <Steam y={-6} />
      <path d="M28 60V20M66 60V16" stroke="#c98a4b" strokeWidth="4" strokeLinecap="round" />
      <path
        d="M18 30h20v9H18v9h20M56 27h20v9H56v10h20"
        fill="none"
        stroke="#f2c078"
        strokeWidth="9"
        strokeLinejoin="round"
        strokeLinecap="round"
      />
      <circle cx="47" cy="48" r="9" fill="#fff" />
      <Bowl color="#e8a33a" dark="#bd7a1c" />
      <Face y={67} s={1.05} />
    </>
  ),
  fish5: (
    <>
      <Plate y={72} />
      <path d="M74 52 94 36q-4 16 0 32Z" fill="#8f5a26" />
      <path d="M6 54Q20 28 50 30 72 32 80 52 72 72 50 76 20 78 6 54Z" fill="#d28a3c" />
      <path d="M44 38l8 28M56 38l6 24" stroke="#7a4313" strokeWidth="5" strokeLinecap="round" />
      <path d="M62 20q18-2 20 14-18 4-20-14Z" fill="#ffe14a" />
      <path d="M66 24l12 8" stroke="#fff" strokeWidth="3" />
      <Face x={27} y={52} s={0.85} />
    </>
  ),
  fish6: (
    <>
      <path d="M12 52Q14 26 36 34 40 14 56 28 76 14 80 36 92 38 88 54Z" fill="#e5442f" />
      <path
        d="M28 46q-10-14 4-20 12 2 10 12-4 6-8 2"
        fill="none"
        stroke="#ffb08a"
        strokeWidth="7"
        strokeLinecap="round"
      />
      <path d="M56 46q-6-16 10-18 14 8 6 18Z" fill="#39425c" />
      <path
        d="M61 43q0-8 5-11M67 43q2-6 2-10"
        stroke="#8c98c4"
        strokeWidth="3"
        strokeLinecap="round"
      />
      <path d="M44 24q-2-10 6-14 6 6 2 14Z" fill="#5fb63d" />
      <Bowl color="#3f8fd6" dark="#2a6cab" />
      <Face y={67} s={1.05} />
    </>
  ),
  // ───────── 섞는 요리 ─────────
  pancake1: (
    <>
      <Plate y={80} />
      {[70, 58, 46].map((y) => (
        <g key={y}>
          <rect x="14" y={y} width="72" height="15" rx="7.5" fill="#b9691f" />
          <rect x="14" y={y - 3} width="72" height="13" rx="6.5" fill="#f3b765" />
        </g>
      ))}
      <path d="M20 42q30-14 60 0 2 8-6 8-2 12-9 2-8 6-14-1-10 12-16 1-14 2-15-10Z" fill="#c9601c" />
      <rect x="40" y="28" width="20" height="13" rx="3" fill="#ffe48f" />
      <Face y={64} s={1} />
    </>
  ),
  vegpancake1: (
    <>
      <circle cx="50" cy="55" r="42" fill="#b8791f" />
      <circle cx="50" cy="51" r="42" fill="#f2c75c" />
      <path
        d="M22 34l18 10M66 22l-8 18M80 48l-14 4M24 66l16-6M46 84l4-16M72 74l-10-10"
        stroke="#4c9f45"
        strokeWidth="7"
        strokeLinecap="round"
      />
      <path
        d="M44 20l2 12M16 50l12 2M80 34l-12 6M32 80l6-10M62 84l0-10"
        stroke="#ff7a2e"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <Face y={50} s={1.15} />
    </>
  ),
  cutlet1: (
    <>
      <Plate y={76} />
      <Leaf x={76} y={36} turn={30} s={0.95} />
      <path d="M10 60Q8 34 34 32 66 24 78 46 84 72 50 76 14 78 10 60Z" fill="#8f4a14" />
      <path d="M10 55Q8 29 34 27 66 19 78 41 84 67 50 71 14 73 10 55Z" fill="#dc9040" />
      <path d="M30 27 24 70M48 24 46 72M64 28 66 66" stroke="#8f4a14" strokeWidth="3" />
      <path d="M14 40q20-14 58-8l-2 9q-30-6-54 8Z" fill="#6d2c14" />
      <Face x={44} y={55} s={1} />
    </>
  ),
  fishfry1: (
    <>
      <Plate y={76} />
      <path d="M68 50 92 32q-6 18 2 36Z" fill="#c97a26" />
      <path d="M8 54Q18 28 46 28 68 30 78 52 68 74 46 76 18 78 8 54Z" fill="#f0ad50" />
      <path
        d="M26 36l4 6M44 32l3 6M60 42l5 4M52 68l5-4M30 68l5-4"
        stroke="#b9691f"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <path d="M50 26q0-14 14-14t14 14Z" fill="#fff" />
      <circle cx="60" cy="20" r="2.4" fill="#58ad48" />
      <circle cx="69" cy="21" r="2.4" fill="#58ad48" />
      <Face x={42} y={52} s={1} />
    </>
  ),
  waffle1: (
    <>
      <circle cx="50" cy="55" r="42" fill="#9c5a18" />
      <circle cx="50" cy="51" r="42" fill="#eda54a" />
      <path
        d="M28 18V84M50 10V92M72 18V84M17 29H83M9 51H91M17 73H83"
        stroke="#b9691f"
        strokeWidth="6"
      />
      <circle cx="50" cy="51" r="21" fill="#f7c27a" />
      <path d="M50 28q-18-2-10-14 10-10 20 0 8 12-10 14Z" fill="#fff" />
      <Face y={52} s={1.05} />
    </>
  ),
  dumpling1: (
    <>
      <rect x="8" y="58" width="84" height="28" rx="6" fill="#b9793f" />
      <path d="M8 68H92M8 77H92" stroke="#8d5a2b" strokeWidth="3" />
      <ellipse cx="50" cy="58" rx="42" ry="10" fill="#e2b06c" />
      <path d="M50 12q22 6 28 34 2 14-28 14T22 46q6-28 28-34Z" fill="#fff6e6" />
      <path
        d="M50 12q-3 10-12 16M50 12q-1 10-3 18M50 12q1 10 4 18M50 12q4 10 12 16"
        fill="none"
        stroke="#dcc6a0"
        strokeWidth="3.5"
        strokeLinecap="round"
      />
      <Face y={43} s={1} />
    </>
  ),
  noodle1: (
    <>
      <Steam />
      <Noodles color="#fff0c4" dark="#dfbf7c" />
      <Cucumber x={32} y={42} r={8} />
      <Carrot x={68} y={42} r={8} />
      <Bowl color="#5fae9a" dark="#3f8574" />
      <Face y={67} s={1.05} />
    </>
  ),
  donut1: (
    <>
      <circle cx="50" cy="54" r="40" fill="#b9691f" />
      <circle cx="50" cy="51" r="40" fill="#eda54a" />
      <path
        d="M50 14q36 0 38 34-4 12-12 6-4 14-14 8-8 12-16 2-12 8-16-4-12 4-18-10Q14 14 50 14Z"
        fill="#ff7fa6"
      />
      <circle cx="50" cy="42" r="10" fill="#2b1b52" />
      <path
        d="M26 34l6 4M40 22l2 7M62 20l-3 7M76 34l-7 3M72 50l-4-5"
        stroke="#fff"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <Face y={72} s={0.9} />
    </>
  ),
  creampasta1: (
    <>
      <Plate y={72} />
      <path d="M16 66q-4-22 18-24 4-18 24-12 24-2 22 18 12 10 2 20-34 12-66-2Z" fill="#fff3d0" />
      <path
        d="M24 60q10-14 26-6t26-4M30 48q12-8 24 0t20-4M42 38q8-6 20 0"
        fill="none"
        stroke="#e3c98e"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <path d="M40 30q-8-8 2-12 8 4-2 12ZM52 28q0-10 9-9 1 10-9 9Z" fill="#4fae3e" />
      <Face y={60} s={1.05} />
    </>
  ),
  spaghetti1: (
    <>
      <Plate y={72} />
      <path d="M14 66q-2-20 20-22 8-14 30-8 22 0 22 30-34 14-72 0Z" fill="#ffcf5c" />
      <path
        d="M22 62q10-10 22-4M60 60q12-4 20 2"
        fill="none"
        stroke="#d99518"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <path d="M26 44q4-22 26-22t26 22q-4 8-12 2-8 10-16 0-12 8-24-2Z" fill="#d8382c" />
      <circle cx="40" cy="32" r="8" fill="#8f3f1e" />
      <circle cx="58" cy="28" r="8" fill="#a14d26" />
      <Face y={60} s={1.05} />
    </>
  ),
  seanoodle1: (
    <>
      <Noodles color="#ffd9a0" dark="#e0913f" />
      <path
        d="M22 44q-8-18 8-20 12 4 6 14"
        fill="none"
        stroke="#ff8a5c"
        strokeWidth="8"
        strokeLinecap="round"
      />
      <path d="M62 44q-4-18 12-20 14 10 4 20Z" fill="#39425c" />
      <path d="M46 26q-4-12 6-14 6 8 0 16Z" fill="#5fb63d" />
      <Bowl color="#d8382c" dark="#9c1f1a" />
      <Face y={67} s={1.05} />
    </>
  ),
  jamtoast1: (
    <>
      <path d="M18 88V48Q6 40 14 26 22 14 50 14t36 12q8 14-4 22v40Z" fill="#b9691f" />
      <path d="M24 83V45Q13 38 20 29q7-9 30-9t30 9q7 9-4 16v38Z" fill="#ffe2a8" />
      <path
        d="M28 36q4-10 22-10t22 10q4 10-4 14l2 18q-8 10-14 0-8 12-14-2-8 8-12-2l2-14q-8-4-4-14Z"
        fill="#e0243f"
      />
      <Face y={50} s={1.1} />
    </>
  ),
  burger1: (
    <>
      <path d="M10 44Q10 12 50 12t40 32Z" fill="#e59a3f" />
      <path
        d="M32 24l4 3M50 19v4M66 25l-4 3M42 32l3 2M60 34l3-2"
        stroke="#fff1d8"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <path
        d="M8 46h84q2 10-8 9-6 8-14 0-6 8-14 0-6 8-14 0-6 8-14 0-6 8-12 0-10 1-8-9Z"
        fill="#62b84a"
      />
      <path d="M12 52h76L74 66Z" fill="#ffc933" />
      <rect x="10" y="58" width="80" height="14" rx="7" fill="#7a3518" />
      <path d="M12 74h76q0 16-16 16H28q-16 0-16-16Z" fill="#dc9040" />
      <Face y={36} s={1} />
    </>
  ),
  frenchtoast1: (
    <>
      <Plate />
      <path d="M12 68 28 34h50l12 34q-38 16-78 0Z" fill="#a85a14" />
      <path d="M12 62 28 28h50l12 34q-38 16-78 0Z" fill="#f2b23c" />
      <path d="M22 58 34 34h40l8 24q-30 10-60 0Z" fill="#ffdc7a" />
      <circle cx="42" cy="24" r="6" fill="#5a5fd0" />
      <circle cx="54" cy="22" r="6" fill="#454ab8" />
      <Strawberry x={68} y={22} s={0.5} />
      <Face x={52} y={49} s={1} />
    </>
  ),
  eggrice1: (
    <>
      <path d="M12 54q0-20 38-20t38 20Z" fill="#fff" />
      <path
        d="M18 46q4-20 24-18 14-8 26 4 16 2 12 16-30 12-62-2Z"
        fill="#fffdf5"
        stroke="#e3dcc4"
        strokeWidth="2.5"
      />
      <circle cx="50" cy="38" r="13" fill="#ffb81c" />
      <path d="M43 34q2-5 7-5" stroke="#ffe8a0" strokeWidth="4" strokeLinecap="round" fill="none" />
      <Bowl color="#ff7a59" dark="#d14f33" />
      <Face y={67} s={1.05} />
    </>
  ),
  meatrice1: (
    <>
      <path d="M12 54q0-16 38-16t38 16Z" fill="#fff" />
      <path d="M22 48q-2-18 16-16 10-14 24-2 18 0 16 18-28 8-56 0Z" fill="#8f3f1e" />
      <path
        d="M30 40q8-8 16 0M50 36q8-8 16 0"
        fill="none"
        stroke="#d9804a"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <path
        d="M44 26l4-6M56 26l4-6M64 32l6-4"
        stroke="#7be06a"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <Bowl color="#8d6bd8" dark="#6546ad" />
      <Face y={67} s={1.05} />
    </>
  ),
  fishrice1: (
    <>
      <path d="M12 54q0-16 38-16t38 16Z" fill="#fff" />
      <path d="M20 48 30 26l16 4-4 20ZM40 48l8-24 16 4-4 22Z" fill="#ff8a5c" />
      <path d="M28 44l6-14M50 44l6-15" stroke="#ffd9c4" strokeWidth="4" strokeLinecap="round" />
      <path d="M62 46q2-18 20-16 4 12-4 18Z" fill="#62b84a" />
      <circle cx="66" cy="28" r="6" fill="#e0243f" />
      <Bowl color="#2f9fb0" dark="#1d7280" />
      <Face y={67} s={1.05} />
    </>
  ),
  friedrice1: (
    <>
      <Plate y={74} />
      <path d="M12 68q2-46 38-46t38 46q-38 16-76 0Z" fill="#f5c04a" />
      <path
        d="M26 44l6 4M40 30l5 5M62 30l-3 6M74 44l-6 3M80 60l-7-2M22 60l7-1"
        stroke="#ff7a2e"
        strokeWidth="6"
        strokeLinecap="round"
      />
      <path
        d="M34 38l3 5M52 26v6M68 38l-4 4M30 54l4-3M72 53l-5 0"
        stroke="#4c9f45"
        strokeWidth="6"
        strokeLinecap="round"
      />
      <Face y={57} s={1.1} />
    </>
  ),
  risotto1: (
    <>
      <Steam y={-4} />
      <ellipse cx="50" cy="52" rx="40" ry="15" fill="#ffe9a8" />
      <path
        d="M22 50q10-8 18 0t18 0 18 0"
        fill="none"
        stroke="#ffc52e"
        strokeWidth="6"
        strokeLinecap="round"
      />
      <path d="M44 42q-6-10 4-14 8 6 0 14Z" fill="#4fae3e" />
      <Bowl color="#f7f1e2" dark="#cdbf9e" />
      <Face y={67} s={1.05} />
    </>
  ),
  porridge1: (
    <>
      <Steam y={-4} />
      <ellipse cx="50" cy="52" rx="40" ry="13" fill="#e9f2cf" />
      <path
        d="M28 50l7 3M44 46l7 3M62 50l7-3M52 56l6 1"
        stroke="#ff8c33"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <path
        d="M36 45l5 0M58 45l5 1M40 56l5 0M72 53l5 0"
        stroke="#4c9f45"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <Bowl color="#8a5a35" dark="#5f3b1f" />
      <Face y={67} s={1.05} />
    </>
  ),
  ricecake1: (
    <>
      <Plate />
      <ellipse cx="50" cy="56" rx="37" ry="29" fill="#e39ab4" />
      <ellipse cx="50" cy="52" rx="37" ry="29" fill="#ffd3e0" />
      <path d="M24 44q6-12 18-15" fill="none" stroke="#fff" strokeWidth="6" strokeLinecap="round" />
      <Strawberry x={50} y={20} s={0.72} />
      <Face y={57} s={1.1} />
    </>
  ),
  tteokbokki1: (
    <>
      <ellipse cx="50" cy="54" rx="40" ry="16" fill="#d8281c" />
      <path
        d="M22 50 44 36M40 52 66 38M60 54 80 42"
        stroke="#ff8a5c"
        strokeWidth="13"
        strokeLinecap="round"
      />
      <path
        d="M22 47 44 33M40 49 66 35M60 51 80 39"
        stroke="#ffc2a0"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <path d="M44 28l22-10 6 12-22 8Z" fill="#f2c078" />
      <path d="M26 34l6-6M80 32l-6-6" stroke="#7be06a" strokeWidth="5" strokeLinecap="round" />
      <Bowl color="#3aa27c" dark="#24775a" />
      <Face y={68} s={1.05} />
    </>
  ),
  steamedegg1: (
    <>
      <Steam y={-6} />
      <path d="M16 54q-2-24 34-24t34 24Z" fill="#ffd95c" />
      <path
        d="M28 42q8-8 18-6"
        fill="none"
        stroke="#fff0a8"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <path
        d="M50 38l5 2M62 42l4 3M42 46l5-1"
        stroke="#4c9f45"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <path d="M6 52h88v8H6Z" fill="#22272e" />
      <path d="M12 58h76q-2 32-38 32T12 58Z" fill="#454d58" />
      <Face y={71} s={1.05} />
    </>
  ),
  eggtart1: (
    <>
      <path d="M12 46h76l-10 38q-28 8-56 0Z" fill="#c97a26" />
      <path d="M26 50l5 34M42 52l2 36M58 52l-2 36M74 50l-5 34" stroke="#94520f" strokeWidth="4" />
      <ellipse cx="50" cy="45" rx="42" ry="15" fill="#eda54a" />
      <ellipse cx="50" cy="43" rx="34" ry="10" fill="#ffd21f" />
      <ellipse cx="40" cy="42" rx="8" ry="3" fill="#b9691f" />
      <ellipse cx="62" cy="45" rx="6" ry="2.4" fill="#b9691f" />
      <Face y={67} s={1.05} />
    </>
  ),
  berrymilk1: (
    <>
      <path d="M32 26h36l12 16v44q0 6-6 6H26q-6 0-6-6V42Z" fill="#ff9dbd" />
      <path d="M32 26h36l12 16H20Z" fill="#ffd3e0" />
      <rect x="32" y="12" width="36" height="16" rx="3" fill="#ff6f98" />
      <path d="M20 42H80" stroke="#ff6f98" strokeWidth="3" />
      <Strawberry x={67} y={77} s={0.5} />
      <Face y={57} s={1.05} />
    </>
  ),
  parfait1: (
    <>
      <path d="M40 78h20l4 14H36Z" fill="#bfe4ee" />
      <path d="M22 30h56L64 80H36Z" fill="#e3f6fb" />
      <path d="M26 38h48l-3 11H29Z" fill="#fff" />
      <path d="M29 49h42l-4 13H33Z" fill="#f0364a" />
      <path d="M33 62h34l-4 14H37Z" fill="#fff3c4" />
      <path d="M22 32q-4-14 12-14 4-12 18-10 16-4 16 10 14 0 10 14Z" fill="#fff" />
      <Strawberry x={38} y={18} s={0.55} />
      <path d="M62 28 72 2" stroke="#b9691f" strokeWidth="7" strokeLinecap="round" />
      <Face y={55} s={0.95} />
    </>
  ),
  fondue1: (
    <>
      <path d="M24 44 12 12M74 44 88 10" stroke="#a9bac3" strokeWidth="4" strokeLinecap="round" />
      <Carrot x={14} y={16} r={9} />
      <Cucumber x={86} y={16} r={9} />
      <ellipse cx="50" cy="46" rx="36" ry="12" fill="#ffc52e" />
      <path d="M12 46h76q2 34-38 34T12 46Z" fill="#c23b52" />
      <path
        d="M14 46h72q0 12-8 10-2 14-9 2-8 4-12-2-4 14-11 1-8 8-12-2-6 8-10-1-10 2-10-8Z"
        fill="#ffd95c"
      />
      <path d="M36 80h28l6 12H30Z" fill="#59626d" />
      <Face y={68} s={0.95} />
    </>
  ),
  seastew1: (
    <>
      <ellipse cx="50" cy="52" rx="40" ry="14" fill="#fff0d8" />
      <path
        d="M26 48q-6-16 8-18 12 4 6 14"
        fill="none"
        stroke="#ff8a5c"
        strokeWidth="8"
        strokeLinecap="round"
      />
      <path d="M50 50q-6-18 10-20 14 6 10 20Z" fill="#e8d3c0" />
      <path
        d="M55 46q0-8 4-12M62 46q2-6 1-12"
        stroke="#b08a70"
        strokeWidth="3"
        strokeLinecap="round"
      />
      <path d="M76 44l6 3M44 54l6 1" stroke="#4c9f45" strokeWidth="5" strokeLinecap="round" />
      <Bowl color="#5a6bc8" dark="#3c4a9c" />
      <Face y={67} s={1.05} />
    </>
  ),
  soup1: (
    <>
      <Steam y={-4} />
      <ellipse cx="50" cy="52" rx="40" ry="14" fill="#ffb347" />
      <path d="M32 52q18-12 36 0-10 6-18 0t-18 0Z" fill="#fff3d0" />
      <path d="M50 44q-4-10 4-14 7 6 0 14Z" fill="#4fae3e" />
      <path
        d="M8 54q-8 2-6 12t14 8M92 54q8 2 6 12t-14 8"
        fill="none"
        stroke="#e2574c"
        strokeWidth="6"
      />
      <Bowl color="#e2574c" dark="#ab352c" />
      <Face y={67} s={1.05} />
    </>
  ),
  meatwrap1: (
    <>
      <Plate y={78} />
      <path d="M8 62Q6 30 30 26 50 10 70 26 94 30 92 62 72 84 50 82 28 84 8 62Z" fill="#4c9f45" />
      <path
        d="M16 58Q18 36 36 34 50 22 64 34 82 36 84 58 66 74 50 72 34 74 16 58Z"
        fill="#9ad86a"
      />
      <path d="M28 44q6-14 22-12t22 12q-4 10-22 8t-22-8Z" fill="#8f3f1e" />
      <path
        d="M36 40q6-6 12 0M52 40q6-6 12 0"
        fill="none"
        stroke="#e08a4c"
        strokeWidth="5"
        strokeLinecap="round"
      />
      <circle cx="50" cy="32" r="5" fill="#e0243f" />
      <Face y={61} s={1.05} />
    </>
  ),
  skewer1: (
    <>
      <path d="M12 92 88 10" stroke="#c98a4b" strokeWidth="6" strokeLinecap="round" />
      <g transform="rotate(43 50 50)">
        <rect x="32" y="2" width="36" height="20" rx="8" fill="#8f3f1e" />
        <rect x="34" y="24" width="32" height="13" rx="6" fill="#5fb63d" />
        <rect x="28" y="38" width="44" height="26" rx="10" fill="#b4602f" />
        <rect x="34" y="66" width="32" height="13" rx="6" fill="#ff8c33" />
        <rect x="32" y="81" width="36" height="18" rx="8" fill="#8f3f1e" />
      </g>
      <Face y={50} s={0.95} />
    </>
  ),
  glassnoodle1: (
    <>
      <Plate y={74} />
      <path d="M12 68q-2-24 20-24 6-18 26-12 24-2 24 18 12 8 6 18-36 14-76 0Z" fill="#a8743c" />
      <path
        d="M20 62q12-14 28-4t30-4M28 48q12-10 24 0t24-2"
        fill="none"
        stroke="#e0b070"
        strokeWidth="4"
        strokeLinecap="round"
      />
      <path
        d="M30 40l10-8M58 34l12 4M22 58l8-8"
        stroke="#4c9f45"
        strokeWidth="6"
        strokeLinecap="round"
      />
      <path d="M46 34l10-6M70 52l8-6" stroke="#ff8c33" strokeWidth="6" strokeLinecap="round" />
      <Face y={62} s={1.05} />
    </>
  ),
  sashimi1: (
    <>
      <path d="M4 62h92L82 84H18Z" fill="#b9793f" />
      <path d="M4 62h92l-3 6H8Z" fill="#e2b06c" />
      <Leaf x={24} y={38} turn={-25} s={0.95} />
      {[30, 46, 62].map((x) => (
        <g key={x}>
          <path
            d={`M${x - 10} 62 ${x + 2} 30l20 4-8 28Z`}
            fill="#ff8a6b"
            stroke="#d9593a"
            strokeWidth="2.5"
          />
          <path d={`M${x} 56l8-20`} stroke="#ffe0d2" strokeWidth="4" strokeLinecap="round" />
        </g>
      ))}
      <circle cx="86" cy="54" r="8" fill="#9ad86a" />
      <Face y={74} s={0.8} />
    </>
  ),
  spicystew1: (
    <>
      <Steam y={-8} />
      <ellipse cx="50" cy="50" rx="40" ry="13" fill="#e5341f" />
      <path d="M20 46q14-18 34-6l12-8v18l-12-4q-18 10-34 0Z" fill="#7fb9dc" />
      <circle cx="28" cy="44" r="2.6" fill={ink} />
      <path d="M70 38l8-8M76 46l8-4" stroke="#7be06a" strokeWidth="5" strokeLinecap="round" />
      <path d="M6 48h88v8H6Z" fill="#22272e" />
      <path d="M12 54h76q-2 36-38 36T12 54Z" fill="#59414a" />
      <Face y={70} s={1.05} />
    </>
  ),
  cheesecake1: (
    <>
      <Plate y={80} />
      <path d="M10 44 62 24q24 4 28 20Z" fill="#fff0b8" />
      <path d="M10 44h80v26H10Z" fill="#ffd95c" />
      <path d="M10 68h80v10H10Z" fill="#a85a14" />
      <path
        d="M10 44 62 24q24 4 28 20 0 8-7 6-4 10-10 0-8 6-14-1-8 12-14 0-10 6-14-1-12 4-21-4Z"
        fill="#e0243f"
      />
      <Strawberry x={64} y={22} s={0.55} />
      <Face y={62} s={0.9} />
    </>
  ),
  hamburg1: (
    <>
      <Plate y={76} />
      <ellipse cx="50" cy="60" rx="38" ry="22" fill="#5f2710" />
      <ellipse cx="50" cy="55" rx="38" ry="22" fill="#944421" />
      <path d="M24 38Q22 20 44 24q14-12 26 2 14 4 6 16-12 8-26 5-20 4-26-9Z" fill="#fff" />
      <circle cx="51" cy="33" r="9" fill="#ffb81c" />
      <Carrot x={14} y={68} r={7} />
      <path d="M84 72q-8-8 0-14 8 6 0 14Z" fill="#5fb63d" />
      <Face y={60} s={1.05} />
    </>
  ),
  // ───────── 도구 ─────────
  sack: (
    <>
      <path d="M26 30Q4 58 14 88q36 10 72 0 10-30-12-58Z" fill="#cf9a5c" />
      <path d="M74 30q22 28 12 58l-14 3q6-32-6-61Z" fill="#a9743b" />
      <path d="M24 30q-8-14 6-16 6-8 14-2 6-6 14 0 8-6 14 2 12 2 4 16Z" fill="#e7bd84" />
      <path d="M26 31h48" stroke="#e23c35" strokeWidth="7" strokeLinecap="round" />
      <circle cx="47" cy="62" r="18" fill="#fff3d6" />
      <path
        d="M47 76V50M47 72q-10-1-11-10 10 0 11 10Zm0 0q10-1 11-10-10 0-11 10Zm0-11q-8-1-9-9 8 0 9 9Zm0 0q8-1 9-9-8 0-9 9Z"
        fill="#d99518"
        stroke="#d99518"
        strokeWidth="2"
      />
    </>
  ),
  basket: (
    <>
      <path d="M18 50Q18 8 50 8t32 42" fill="none" stroke="#8d5a2b" strokeWidth="7" />
      <Leaf x={32} y={38} turn={-22} s={0.95} />
      <path d="M58 52 72 20l10 30Z" fill="#ff8c33" />
      <path d="M72 20q-7-10 0-14 7 4 0 14Z" fill="#4fae3e" />
      <Strawberry x={54} y={40} s={0.7} />
      <path d="M8 50h84l-9 36q-33 10-66 0Z" fill="#d79a5b" />
      <path
        d="M12 62q38 9 76 0M15 75q35 9 70 0M30 54l4 34M50 56v35M70 54l-4 34"
        fill="none"
        stroke="#a86b35"
        strokeWidth="4"
      />
      <rect x="5" y="45" width="90" height="11" rx="5.5" fill="#b9793f" />
    </>
  ),
  fridge: (
    <>
      <path d="M28 88h8v7h-8ZM64 88h8v7h-8Z" fill="#33565c" />
      <rect x="19" y="6" width="62" height="85" rx="14" fill="#38a8a8" />
      <rect x="19" y="6" width="54" height="85" rx="14" fill="#6bd3cd" />
      <path d="M19 38h62" stroke="#2b8585" strokeWidth="4" />
      <path d="M65 20v10M65 47v16" stroke="#fff" strokeWidth="6" strokeLinecap="round" />
      <path d="M29 18v10" stroke="#c5f5ef" strokeWidth="5" strokeLinecap="round" />
      <path d="M41 52c7 0 12 11 12 18s-5 12-12 12-12-5-12-12 5-18 12-18Z" fill="#fff3d6" />
      <circle cx="41" cy="70" r="5.5" fill="#ffb81c" />
    </>
  ),
  cooler: (
    <>
      <path d="M22 34Q22 6 50 6t28 28" fill="none" stroke="#cfe6ff" strokeWidth="7" />
      <rect x="8" y="38" width="84" height="52" rx="10" fill="#2f6fc4" />
      <rect x="8" y="38" width="76" height="52" rx="10" fill="#4f97ea" />
      <rect x="4" y="26" width="92" height="20" rx="8" fill="#fff" />
      <path d="M8 41h84" stroke="#b9d6ee" strokeWidth="5" strokeLinecap="round" />
      <path d="M20 26l6-13 13 5 3 8ZM54 26l4-10 13 2 5 8Z" fill="#c5f1ff" />
      <path d="M62 65 76 54v20Z" fill="#fff" />
      <path d="M26 64q18-20 38 0-20 18-38 0Z" fill="#fff" />
      <circle cx="37" cy="62" r="3" fill="#2f6fc4" />
    </>
  ),
};

const star = "M0-12 3.5-4 12-3.5 5.5 2 7.5 11 0 6-7.5 11-5.5 2-12-3.5-3.5-4Z";
const levels = [1, 2, 3];

/** 이름 → 그림. 도구는 단계마다 같은 그림에 별이 는다 ("sack2"). */
export const drawings: Record<string, ReactNode> = Object.fromEntries(
  Object.entries(art).flatMap(([name, body]): [string, ReactNode][] =>
    name in tools
      ? levels.map((level) => [
          `${name}${level}`,
          <>
            {body}
            {levels.slice(0, level).map((n) => (
              <path
                key={n}
                transform={`translate(${50 + (n - (level + 1) / 2) * 24} 88)`}
                d={star}
                fill="#ffd21f"
                stroke="#7a4a00"
                strokeWidth="2.5"
                strokeLinejoin="round"
              />
            ))}
          </>,
        ])
      : [[name, body]],
  ),
);
