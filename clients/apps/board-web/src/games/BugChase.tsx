import type { GameProps } from "../types";
import { press, seatColor, useFrame } from "../ui";

interface View {
  pieces: [number, number, number, number][];
  bug: [number, number, number, number];
  movedAt: number;
  stepMs: number;
  caught: number[];
  goal: number;
  turn: number;
  die: number;
  lastCatch: number;
  lastPiece: number;
}

const names = ["포크", "나이프", "숟가락", "아무거나"];
const corners: [number, number][] = [
  [0, 0],
  [7, 7],
  [7, 0],
  [0, 7],
]; // [열, 행] — 서버의 자리 순서와 같다

/** 두 칸 길이(가로 방향으로 그린 것)의 식기. */
function Shape({ kind }: { kind: number }) {
  if (kind === 0)
    return (
      <g fill="#c9d1d8" stroke="#6d7780" strokeWidth="1">
        <rect x="-44" y="-3" width="58" height="6" rx="3" />
        <path d="M12 -8 H42 V-5 H22 V-1.500 H42 V1.500 H22 V5 H42 V8 H12 Q6 0 12 -8 Z" />
      </g>
    );
  if (kind === 1)
    return (
      <g stroke="#6d7780" strokeWidth="1">
        <rect x="-44" y="-4" width="38" height="8" rx="4" fill="#8a5a3a" />
        <path d="M-6 -4 H34 Q44 -3 44 3 Q30 6 -6 4 Z" fill="#dfe5ea" />
      </g>
    );
  return (
    <g fill="#d9c08a" stroke="#8d7440" strokeWidth="1">
      <rect x="-44" y="-3" width="62" height="6" rx="3" />
      <ellipse cx="29" cy="0" rx="15" ry="9" />
      <ellipse cx="30" cy="0" rx="10" ry="5" fill="#c4a868" stroke="none" />
    </g>
  );
}

export function BugChase({ view, you, players, act, over }: GameProps<View>) {
  const now = useFrame(!over);
  const mine = view.turn === you && !over;
  const [r, c, fr, fc] = view.bug;
  const t = Math.min(1, Math.max(0, (now - view.movedAt) / view.stepMs));
  const x = (fc + (c - fc) * t + 0.5) * 48;
  const y = (fr + (r - fr) * t + 0.5) * 48;
  const heading = r === fr && c === fc ? 0 : (Math.atan2(r - fr, c - fc) * 180) / Math.PI + 90;
  const wiggle = r === fr && c === fc ? 0 : Math.sin(now / 45) * 9;

  return (
    <div className="game bug-chase">
      <div className="status-line">
        {players.map((p, i) => (
          <span key={p.userId} className={view.turn === i && !over ? "now" : ""}>
            <b style={{ color: seatColor(i) }}>{p.name}</b> {"🪲".repeat(view.caught[i] ?? 0)}
            {view.caught[i]}/{view.goal}
          </span>
        ))}
      </div>
      <p className={`bug-die ${mine ? "mine" : ""}`} key={`${view.turn}-${view.die}`}>
        {over
          ? ""
          : `${mine ? "내 차례" : `${players[view.turn]?.name}님`}: ${view.die === 3 ? "★ 아무 식기나" : names[view.die]} 돌리기`}
      </p>
      <svg viewBox="-8 -8 400 400" className="bug-board" role="img" aria-label="식탁">
        <rect x="-6" y="-6" width="396" height="396" rx="14" fill="#a9743f" />
        <rect width="384" height="384" rx="4" fill="#f4e7cd" />
        {Array.from({ length: 64 }, (_, i) => i)
          .filter((i) => (Math.floor(i / 8) + i) % 2 === 0)
          .map((i) => (
            <rect
              key={i}
              x={(i % 8) * 48}
              y={Math.floor(i / 8) * 48}
              width="48"
              height="48"
              fill="#ecdcb9"
            />
          ))}
        {corners.map(([cx, cy], i) =>
          i < players.length ? (
            <g
              key={players[i]?.userId}
              transform={`translate(${cx * 48} ${cy * 48})`}
              className={view.lastCatch === i ? "trap caught" : "trap"}
            >
              <rect x="3" y="3" width="42" height="42" rx="9" fill={seatColor(i)} opacity="0.850" />
              <text
                x="24"
                y="30"
                textAnchor="middle"
                fontSize={i === you ? 15 : 20}
                fontWeight="700"
                fill="#fff"
              >
                {i === you ? "나" : "◎"}
              </text>
            </g>
          ) : (
            <rect
              key={`shut-${cx}-${cy}`}
              x={cx * 48}
              y={cy * 48}
              width="48"
              height="48"
              fill="#a9743f"
            />
          ),
        )}
        {view.pieces.map(([pr, pc, kind, vertical], i) => {
          const can = mine && (view.die === 3 || view.die === kind);
          return (
            <g
              key={`${pr}-${pc}`}
              transform={`translate(${pc * 48} ${pr * 48})`}
              {...press(can ? () => void act({ type: "rotate", piece: i }) : null, names[kind])}
            >
              {can && <circle r="21" className="can-turn" />}
              <g
                style={{
                  transform: `rotate(${vertical ? 90 : 0}deg)`,
                  transition: "transform .18s",
                }}
              >
                <Shape kind={kind} />
              </g>
              <circle r="4" fill="#5b4630" />
              {can && <circle r="24" fill="transparent" />}
            </g>
          );
        })}
        <g transform={`translate(${x} ${y}) rotate(${heading + wiggle})`} pointerEvents="none">
          <path
            d="M-7 -6 l-8 -5 M-8 1 h-9 M-7 7 l-8 6 M7 -6 l8 -5 M8 1 h9 M7 7 l8 6 M-3 -14 l-4 -8 M3 -14 l4 -8"
            stroke="#4a2c12"
            strokeWidth="2"
          />
          <ellipse rx="9" ry="14" fill="#8a4f1d" />
          <path d="M0 -8 V13" stroke="#4a2c12" />
          <circle cy="-12" r="5.500" fill="#4a2c12" />
        </g>
      </svg>
    </div>
  );
}
