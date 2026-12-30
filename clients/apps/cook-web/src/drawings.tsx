/** 모두 직접 그린 그림 (100×100). 재료는 재료답게, 요리는 접시에 담겨 웃는 얼굴로. */
import type { ReactNode } from "react";
import { tools } from "./game";

const ink = "#4b2b2b";

function Face({ x = 50, y = 50, s = 1 }: { x?: number; y?: number; s?: number }) {
  return (
    <g transform={`translate(${x} ${y}) scale(${s})`}>
      <ellipse cx="-15" cy="6" rx="4.5" ry="3" fill="#ff6f6f" opacity=".55" />
      <ellipse cx="15" cy="6" rx="4.5" ry="3" fill="#ff6f6f" opacity=".55" />
      <circle cx="-9" r="3.6" fill={ink} />
      <circle cx="9" r="3.6" fill={ink} />
      <circle cx="-7.8" cy="-1.4" r="1.3" fill="#fff" />
      <circle cx="10.2" cy="-1.4" r="1.3" fill="#fff" />
      <path
        d="M-4.5 4q4.5 6 9 0"
        fill="none"
        stroke={ink}
        strokeWidth="2.4"
        strokeLinecap="round"
      />
    </g>
  );
}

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
