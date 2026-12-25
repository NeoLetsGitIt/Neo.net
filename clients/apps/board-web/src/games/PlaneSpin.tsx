import { useCallback, useState } from "react";
import { serverNow } from "../session";
import type { GameProps } from "../types";
import { hasKeyboard, seatColor, useFrame, useSpace } from "../ui";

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
        aria-label="비행기 경기장"
      >
        <circle r="160" fill="#bfe3f2" />
        <circle r="92" fill="#8ccf7e" />
        <circle r="26" fill="#6cb25e" />
        <circle r={R} fill="none" stroke="#fff8" strokeWidth="26" />
        <path d="M-9 0 L0 -26 L9 0 Z" fill="#b5744a" />
        <rect x="-11" y="-2" width="22" height="16" fill="#e6d3a8" />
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
                strokeWidth={up ? 15 : 9}
                strokeLinecap="round"
                fill="none"
              />
              <path
                d={arc(center - 2.5, center + 2.5, up ? R - 6 : R + 14)}
                stroke="#fff"
                strokeWidth={up ? 15 : 9}
                fill="none"
              />
              {Array.from({ length: view.coins[i] ?? 0 }, (_, k) => {
                const [cx, cy] = point(center + view.coinOffset + k * 6, R + 24);
                return (
                  <circle
                    key={`coin-${k}`}
                    cx={cx}
                    cy={cy}
                    r="7"
                    fill="#f4c238"
                    stroke="#a87b12"
                    strokeWidth="1.500"
                  />
                );
              })}
              <text
                x={nx}
                y={ny}
                textAnchor="middle"
                dominantBaseline="middle"
                fontSize="11"
                fontWeight="700"
                fill="#1d3b2a"
              >
                {p.name}
              </text>
            </g>
          );
        })}
        <line x1="0" y1="-14" x2={px} y2={py} stroke="#5b6472" strokeWidth="2" />
        <ellipse cx={point(angle, R)[0]} cy={point(angle, R)[1]} rx="13" ry="8" fill="#0003" />
        <g transform={`translate(${px} ${py}) rotate(${angle + 90}) scale(${1 + height * 0.7})`}>
          <rect x="-16" y="-5" width="32" height="10" rx="5" fill="#d64545" />
          <rect x="-3" y="-17" width="9" height="34" rx="4" fill="#f08a5d" />
          <rect x="-17" y="-8" width="6" height="16" rx="3" fill="#f08a5d" />
          <circle cx="7" cy="0" r="3.500" fill="#fff" />
          <rect x="15" y="-9" width="2.500" height="18" rx="1" fill="#444" />
        </g>
      </svg>
      <p className="hint" key={view.events}>
        {over || (view.lastHit < 0 && view.lastLoss < 0)
          ? "비행기가 내 채 앞에 오면 튕기세요"
          : `${view.lastHit >= 0 ? `${players[view.lastHit]?.name} 정확도 ${view.lastQuality}%` : ""}${view.lastLoss >= 0 ? ` · 마지막으로 코인을 잃은 사람: ${players[view.lastLoss]?.name}` : ""}`}
      </p>
      <button
        type="button"
        className={`tap ${resting ? "resting" : ""}`}
        disabled={!alive}
        onPointerDown={tap}
      >
        {alive ? "튕기기!" : over ? "끝" : "탈락"}
        {hasKeyboard && <small>스페이스바</small>}
      </button>
    </div>
  );
}
