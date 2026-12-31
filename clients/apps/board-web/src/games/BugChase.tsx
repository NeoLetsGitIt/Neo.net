import { useEffect } from "react";
import { animals } from "../art";
import { sound } from "../sound";
import { t as say } from "../text";
import type { GameProps } from "../types";
import { Art, Avatar, press, seatColor, useFrame } from "../ui";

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

const names = [
  say("bug_chase.fork"),
  say("bug_chase.knife"),
  say("bug_chase.spoon"),
  say("bug_chase.any"),
];
const corners: [number, number][] = [
  [0, 0],
  [7, 7],
  [7, 0],
  [0, 7],
]; // [열, 행] — 서버의 자리 순서와 같다

export function BugChase({ view, you, players, act, over }: GameProps<View>) {
  const now = useFrame(!over);
  const mine = view.turn === you && !over;
  const total = view.caught.reduce((a, b) => a + b, 0);
  useEffect(() => {
    if (total) sound("good");
  }, [total]);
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
            <Avatar seat={i} mood={view.lastCatch === i ? "happy" : "idle"} />
            <b>
              {view.caught[i]}/{view.goal}
            </b>
          </span>
        ))}
      </div>
      <div className={`bug-die ${mine ? "mine" : ""}`} key={`${view.turn}-${view.die}`}>
        {!over && (
          <>
            {view.die === 3 ? <Art id="star" /> : <Art id={`tool-${view.die}`} />}
            {say(
              "bug_chase.turn_tool",
              mine ? say("bug_chase.my_turn") : say("bug_chase.player", players[view.turn]?.name),
              view.die === 3 ? say("bug_chase.any_tool") : names[view.die],
            )}
          </>
        )}
      </div>
      <svg
        viewBox="-8 -8 400 400"
        className="bug-board"
        role="img"
        aria-label={say("bug_chase.table")}
      >
        <rect x="-8" y="-8" width="400" height="400" rx="24" fill="#c98344" />
        <rect x="-8" y="-8" width="400" height="394" rx="24" fill="#eeb06c" />
        <rect width="384" height="384" rx="14" fill="#fff6e4" />
        {Array.from({ length: 64 }, (_, i) => i)
          .filter((i) => (Math.floor(i / 8) + i) % 2 === 0)
          .map((i) => (
            <rect
              key={i}
              x={(i % 8) * 48}
              y={Math.floor(i / 8) * 48}
              width="48"
              height="48"
              rx="8"
              fill="#ffe7c2"
            />
          ))}
        {corners.map(([cx, cy], i) =>
          i < players.length ? (
            <g
              key={players[i]?.userId}
              transform={`translate(${cx * 48} ${cy * 48})`}
              className={view.lastCatch === i ? "trap caught" : "trap"}
            >
              <rect x="2" y="2" width="44" height="44" rx="14" fill={seatColor(i)} />
              <circle cx="24" cy="24" r="18" fill="#fff" />
              <Art
                id={`${animals[i]}-${view.lastCatch === i ? "happy" : "idle"}`}
                x={8}
                y={7}
                size={32}
              />
            </g>
          ) : (
            <rect
              key={`shut-${cx}-${cy}`}
              x={cx * 48}
              y={cy * 48}
              width="48"
              height="48"
              rx="10"
              fill="#eeb06c"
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
                <Art id={`tool-${kind}`} x={-48} y={-48} size={96} />
              </g>
              <circle r="4.5" fill="#ffc02e" stroke="#fff" strokeWidth="2" />
              {can && <circle r="24" fill="transparent" />}
            </g>
          );
        })}
        <g transform={`translate(${x} ${y}) rotate(${heading + wiggle})`} pointerEvents="none">
          <Art id="bug" x={-25} y={-26} size={50} />
        </g>
      </svg>
    </div>
  );
}
