import { useCallback, useEffect, useState } from "react";
import { animals } from "../art";
import { serverNow } from "../session";
import { sound } from "../sound";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, hasKeyboard, seatColor, useFrame, useSpace } from "../ui";

interface View {
  coins: number[];
  a0: number;
  t0: number;
  speed: number;
  airFrom: number;
  airTo: number;
  tapAt: number[];
  lastHit: number;
  lastQuality: number;
  lastLoss: number;
  events: number;
  reach: number;
  coinOffset: number;
  cooldown: number;
}

const R = 118;
const point = (angle: number, r: number): [number, number] => [
  Math.cos((angle * Math.PI) / 180) * r,
  Math.sin((angle * Math.PI) / 180) * r,
];

function arc(from: number, to: number, r: number) {
  const [x1, y1] = point(from, r);
  const [x2, y2] = point(to, r);
  return `M${x1} ${y1} A${r} ${r} 0 0 1 ${x2} ${y2}`;
}

export function PlaneSpin({ view, you, players, act, over }: GameProps<View>) {
  const now = useFrame(!over);
  const [localTap, setLocalTap] = useState(0);
  const alive = !over && (view.coins[you] ?? 0) > 0;
  const tap = useCallback(() => {
    const at = Math.round(serverNow());
    setLocalTap(at);
    void act({ type: "tap", at });
  }, [act]);
  useSpace(tap, alive);
  const hit = view.lastHit === you;
  useEffect(() => {
    if (view.events) sound(hit ? "good" : "pop");
  }, [view.events, hit]);

  // 내 자리가 언제나 아래쪽(90도)에 오게 돌려 그린다
  const seatAngle = (seat: number) => (seat * 360) / players.length;
  const turn = 90 - seatAngle(you);
  const angle = view.a0 + view.speed * (now - view.t0) + turn;
  const flying = now >= view.airFrom && now < view.airTo;
  const progress = flying ? (now - view.airFrom) / (view.airTo - view.airFrom) : 0;
  const height = flying ? 4 * progress * (1 - progress) : 0;
  const [px, py] = point(angle, R - height * 26);
  const resting = now < Math.max(localTap, view.tapAt[you] ?? 0) + view.cooldown;

  return (
    <div className="game plane-spin">
      <svg
        viewBox="-170 -170 340 340"
        className="plane-board"
        role="img"
        aria-label={t("plane_spin.arena")}
      >
        <circle r="164" fill="#ffffff" />
        <circle r="158" fill="#9fe0ff" />
        <circle r={R} fill="none" stroke="#ffffff99" strokeWidth="28" />
        <circle r="93" cy="4" fill="#4f9f4c" />
        <circle r="92" fill="#8edb72" />
        <circle r="60" fill="#a8e88a" />
        <Art id="hut" x={-31} y={-38} size={62} />
        {players.map((p, i) => {
          const center = seatAngle(i) + turn;
          const out = (view.coins[i] ?? 0) <= 0;
          const tapped = i === you ? Math.max(localTap, view.tapAt[i] ?? 0) : (view.tapAt[i] ?? 0);
          const up = now - tapped < 170;
          const [nx, ny] = point(center, 74);
          return (
            <g key={p.userId} opacity={out ? 0.3 : 1}>
              <path
                d={arc(center - view.reach, center + view.reach, up ? R - 6 : R + 14)}
                stroke={seatColor(i)}
                strokeWidth={up ? 18 : 12}
                strokeLinecap="round"
                fill="none"
              />
              <path
                d={arc(center - 2.5, center + 2.5, up ? R - 6 : R + 14)}
                stroke="#fff"
                strokeWidth={up ? 18 : 12}
                fill="none"
              />
              {Array.from({ length: view.coins[i] ?? 0 }, (_, k) => {
                const [cx, cy] = point(center + view.coinOffset + k * 6, R + 24);
                return <Art key={`coin-${k}`} id="coin" x={cx - 9} y={cy - 9} size={18} />;
              })}
              <circle cx={nx} cy={ny} r="17" fill="#fff" stroke={seatColor(i)} strokeWidth="3" />
              <Art
                id={`${animals[i % animals.length]}-${out ? "sleep" : tapped && up ? "happy" : "idle"}`}
                x={nx - 15}
                y={ny - 15}
                size={30}
              />
              <text
                x={nx}
                y={ny + 27}
                textAnchor="middle"
                fontSize="10"
                fontWeight="800"
                fill="#1d4a2a"
              >
                {i === you ? t("common.me") : p.name}
              </text>
            </g>
          );
        })}
        <line
          x1="0"
          y1="-14"
          x2={px}
          y2={py}
          stroke="#ffffff"
          strokeWidth="3"
          strokeDasharray="1 6"
          strokeLinecap="round"
        />
        <ellipse cx={point(angle, R)[0]} cy={point(angle, R)[1]} rx="13" ry="8" fill="#0003" />
        <g transform={`translate(${px} ${py}) rotate(${angle + 90}) scale(${1 + height * 0.7})`}>
          <Art id="plane" x={-28} y={-28} size={56} />
        </g>
      </svg>
      <p className="hint" key={view.events}>
        {over || (view.lastHit < 0 && view.lastLoss < 0)
          ? t("plane_spin.hint_tap")
          : `${view.lastHit >= 0 ? t("plane_spin.accuracy", players[view.lastHit]?.name, view.lastQuality) : ""}${view.lastLoss >= 0 ? t("plane_spin.last_loss_tag", players[view.lastLoss]?.name) : ""}`}
      </p>
      <button
        type="button"
        className={`tap ${resting ? "resting" : ""}`}
        disabled={!alive}
        onPointerDown={tap}
      >
        {alive ? t("plane_spin.tap") : over ? t("plane_spin.end") : t("plane_spin.out")}
        {hasKeyboard && <small>{t("plane_spin.space_key")}</small>}
      </button>
    </div>
  );
}
