import { t } from "./text";

/** 비 오는 밤 골목. 그림은 멈춰 있고 비만 움직인다 (transform 만 써서 폰에서도 가볍다). */
const pink = "#ff8cc3";
const blue = "#6fcbf5";
const amber = "#ffcf7d";

/** 네온관: 같은 선을 굵고 흐린 것부터 겹친다 (흐림 필터보다 싸다). */
const Tube = ({ d, color, width = 5 }: { d: string; color: string; width?: number }) => (
  <g fill="none" stroke={color} strokeLinecap="round" strokeLinejoin="round">
    <path d={d} strokeWidth={width * 5} opacity=".1" />
    <path d={d} strokeWidth={width * 2.6} opacity=".22" />
    <path d={d} strokeWidth={width} />
    <path d={d} strokeWidth={width * 0.35} stroke="#fff" opacity=".85" />
  </g>
);

/** 늘 같은 자리에 불이 켜지게, 번호로 정하는 난수. */
const lot = (n: number) => ((Math.sin(n * 127.1) * 43758.5453) % 1) ** 2;

function Tower({
  x,
  y,
  w,
  color,
  seed,
}: {
  x: number;
  y: number;
  w: number;
  color: string;
  seed: number;
}) {
  const columns = Math.floor((w - 16) / 24);
  const windows = Array.from({ length: columns * 14 }, (_, i) => i).filter(
    (i) => lot(seed + i) > 0.42,
  );
  return (
    <>
      <rect x={x} y={y} width={w} height={900 - y} fill={color} />
      {windows.map((i) => (
        <rect
          key={i}
          x={x + 12 + (i % columns) * 24}
          y={y + 20 + Math.floor(i / columns) * 34}
          width="11"
          height="17"
          fill={lot(seed * 3 + i) > 0.5 ? blue : amber}
          opacity={0.25 + lot(seed * 7 + i) * 0.5}
        />
      ))}
    </>
  );
}

const Bricks = ({ x, w }: { x: number; w: number }) => (
  <>
    <rect x={x} y="150" width={w} height="620" fill="#43201a" />
    <rect x={x} y="150" width={w} height="620" fill="url(#bricks)" />
    <rect x={x - 8} y="138" width={w + 16} height="18" fill="#2a120f" />
  </>
);

export function Scene() {
  return (
    <div className="scene" aria-hidden="true">
      <svg viewBox="0 0 1200 900" preserveAspectRatio="xMidYMax slice">
        <title>{t("scene.title")}</title>
        <defs>
          <linearGradient id="sky" x1="0" y1="0" x2="0" y2="1">
            <stop offset="0" stopColor="#0a0c22" />
            <stop offset=".6" stopColor="#1c2458" />
            <stop offset="1" stopColor="#4b2a63" />
          </linearGradient>
          <pattern id="bricks" width="56" height="32" patternUnits="userSpaceOnUse">
            <path d="M0 1H56M0 17H56M14 1V17M42 17V32" stroke="#2a120f" strokeWidth="2.5" />
            <rect x="16" y="3" width="38" height="12" fill="#5a2c22" opacity=".6" />
          </pattern>
          <linearGradient id="street" x1="0" y1="0" x2="0" y2="1">
            <stop offset="0" stopColor="#1a1f4a" />
            <stop offset="1" stopColor="#070817" />
          </linearGradient>
          <linearGradient id="fade" x1="0" y1="0" x2="0" y2="1">
            <stop offset="0" stopColor="#fff" stopOpacity=".55" />
            <stop offset="1" stopColor="#fff" stopOpacity="0" />
          </linearGradient>
          <mask id="wet">
            <rect y="770" width="1200" height="130" fill="url(#fade)" />
          </mask>
        </defs>
        <rect width="1200" height="900" fill="url(#sky)" />
        <Tower x={300} y={250} w={150} color="#141a42" seed={11} />
        <Tower x={690} y={190} w={170} color="#121838" seed={29} />
        <Tower x={440} y={330} w={130} color="#0f1433" seed={47} />
        <Tower x={560} y={270} w={140} color="#161c48" seed={83} />

        <Bricks x={-40} w={360} />
        <Bricks x={880} w={360} />
        {/* 왼쪽: 따뜻한 창문과 국수 간판 */}
        <rect x="40" y="480" width="190" height="180" rx="6" fill="#ffcf7d" />
        <path d="M40 570H230M135 480V660" stroke="#43201a" strokeWidth="8" />
        <path d="M22 470H248L232 505H38Z" fill="#b8323f" />
        <path d="M64 470H106L98 505H64ZM148 470H190L180 505H146Z" fill="#fff1d8" />
        <Tube
          d="M70 250Q70 330 140 330T210 250ZM60 250H220M118 350H162M150 240 206 170M168 244 226 184"
          color={pink}
          width={6}
        />
        <Tube d="M104 222q-12-14 0-28t0-28M136 214q-12-14 0-28t0-24" color={amber} width={4} />
        {/* 오른쪽: 문과 24시 간판 */}
        <rect x="950" y="500" width="130" height="270" rx="6" fill="#ff9a7a" opacity=".85" />
        <path d="M1015 500V770M950 590H1080" stroke="#43201a" strokeWidth="7" />
        <Tube d="M930 210H1120V400H930Z" color={blue} width={6} />
        <Tube
          d="M962 268q0-26 24-26t24 24q0 20-48 60H1014M1072 326V242L1034 300H1090"
          color={amber}
          width={6}
        />
        <Tube d="M968 366H1082" color={pink} width={5} />
        {/* 젖은 길에 비친 불빛 */}
        <rect y="770" width="1200" height="130" fill="url(#street)" />
        <g mask="url(#wet)">
          <path d="M50 770h170l20 130H20Z" fill={amber} />
          <path d="M290 770h40l8 130h-60Z" fill={pink} />
          <path d="M520 770h160l30 130H480Z" fill="#8d6bd8" />
          <path d="M800 770h40l10 130h-60Z" fill={blue} />
          <path d="M945 770h140l24 130H920Z" fill="#ff9a7a" />
        </g>
        <path d="M0 770H1200" stroke="#0a0c22" strokeWidth="6" />
      </svg>
      <div className="rain" />
      <div className="rain near" />
    </div>
  );
}
