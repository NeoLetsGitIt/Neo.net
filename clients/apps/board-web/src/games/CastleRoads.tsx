import { type PointerEvent, useRef, useState } from "react";
import type { GameProps } from "../types";
import { Btn, press, seatColor } from "../ui";
import { anchor, tiles } from "./castleTiles";

interface View {
  board: [string, number, number, number][];
  followers: [number, number, number][];
  current: string | null;
  placements: [number, number, number][];
  spots: number[];
  left: number[];
  scores: number[];
  deck: number;
  turn: number;
}

const caps: Record<string, string> = {
  "0": "M0 0 Q50 52 100 0 Z",
  "0,1,2,3": "M0 0 H100 V100 H0 Z",
  "0,3": "M0 0 H100 Q88 88 0 100 Z",
  "1,3": "M0 0 Q50 34 100 0 V100 Q50 66 0 100 Z",
  "0,2": "M0 0 H100 Q66 50 100 100 H0 Q34 50 0 0 Z",
  "0,1,3": "M0 0 H100 V100 Q50 58 0 100 Z",
};

/** 도시(붉은 지붕) · 길 · 수도원을 변 자료에서 그린다. */
export function TileArtwork({ id, rot }: { id: string; rot: number }) {
  const t = tiles[id];
  if (!t) return null;
  const junction = t.roads.length > 2;
  return (
    <g transform={`rotate(${rot * 90} 50 50)`}>
      <rect width="100" height="100" fill="#8fbf69" />
      <path
        d="M14 58 q3 -7 6 0 M74 66 q3 -7 6 0 M58 82 q3 -7 6 0"
        stroke="#76a652"
        strokeWidth="2"
        fill="none"
      />
      {t.roads.map((road) => {
        const [a = 0, b] = road;
        const path =
          b === undefined ? "M50 0 V50" : b - a === 2 ? "M50 0 V100" : "M50 0 Q50 50 100 50";
        return (
          <g key={road.join()} transform={`rotate(${a * 90} 50 50)`} fill="none">
            <path d={path} stroke="#6b6250" strokeWidth="13" />
            <path d={path} stroke="#f5eeda" strokeWidth="9" />
          </g>
        );
      })}
      {junction && (
        <circle cx="50" cy="50" r="10" fill="#b5744a" stroke="#6b4327" strokeWidth="2" />
      )}
      {t.cities.map((city) => (
        <g
          key={city.join()}
          transform={city.length === 1 ? `rotate(${(city[0] ?? 0) * 90} 50 50)` : undefined}
        >
          <path
            d={caps[city.length === 1 ? "0" : city.join()]}
            fill="#cf9160"
            stroke="#7a4a2a"
            strokeWidth="4"
            strokeLinejoin="round"
          />
          <path
            d="M38 14 l5 -6 5 6 v6 h-10 z M54 13 l5 -6 5 6 v6 h-10 z"
            fill="#a94f3b"
            stroke="#7a4a2a"
          />
        </g>
      ))}
      {t.shield && (
        <path
          d="M12 12 h16 v10 q0 8 -8 11 q-8 -3 -8 -11 z"
          fill="#2f6fd0"
          stroke="#fff"
          strokeWidth="2"
        />
      )}
      {t.monastery && (
        <g stroke="#6b4327" strokeWidth="2">
          <path d="M32 66 V46 L50 32 L68 46 V66 Z" fill="#efe3c6" />
          <path d="M28 47 L50 29 L72 47" fill="none" stroke="#a94f3b" strokeWidth="6" />
          <path d="M50 26 V14 M45 19 H55" stroke="#6b4327" strokeWidth="3" />
        </g>
      )}
    </g>
  );
}

function Follower({ x, y, color }: { x: number; y: number; color: string }) {
  return (
    <g transform={`translate(${x} ${y})`}>
      <path
        d="M0 -11 a5 5 0 0 1 4 8 l8 4 -3 4 -4 -1 4 8 h-6 l-3 -5 -3 5 h-6 l4 -8 -4 1 -3 -4 8 -4 a5 5 0 0 1 4 -8 z"
        fill={color}
        stroke="#fff"
        strokeWidth="2"
      />
    </g>
  );
}

export function CastleRoads({ view, you, players, act, over }: GameProps<View>) {
  const [ghost, setGhost] = useState<[number, number, number] | null>(null);
  const [zoom, setZoom] = useState(1);
  const [pan, setPan] = useState<[number, number]>([0, 0]);
  const drag = useRef<{ x: number; y: number; pan: [number, number]; moved: boolean } | null>(null);
  const svg = useRef<SVGSVGElement>(null);
  const mine = view.turn === you && !over;
  const last = view.board[view.board.length - 1];

  // 놓인 타일 + 놓을 수 있는 칸이 모두 보이게
  const xs = view.board.map((b) => b[1]);
  const ys = view.board.map((b) => b[2]);
  const minX = Math.min(...xs) - 1;
  const minY = Math.min(...ys) - 1;
  const width = Math.max(5, Math.max(...xs) - minX + 2);
  const height = Math.max(4, Math.max(...ys) - minY + 2);
  const box = [
    (minX + (width * (1 - 1 / zoom)) / 2) * 100 + pan[0],
    (minY + (height * (1 - 1 / zoom)) / 2) * 100 + pan[1],
    (width * 100) / zoom,
    (height * 100) / zoom,
  ];

  const spots = new Map<string, number[]>();
  for (const [x, y, rot] of view.placements)
    spots.set(`${x},${y}`, [...(spots.get(`${x},${y}`) ?? []), rot]);
  const valid = ghost && spots.get(`${ghost[0]},${ghost[1]}`)?.includes(ghost[2]) ? ghost : null;

  const choose = (x: number, y: number, rots: number[]) => {
    if (drag.current?.moved) return;
    const at = valid && valid[0] === x && valid[1] === y ? rots.indexOf(valid[2]) : -1;
    setGhost([x, y, rots[(at + 1) % rots.length] as number]);
  };

  const down = (e: PointerEvent) => {
    drag.current = { x: e.clientX, y: e.clientY, pan, moved: false };
  };
  const move = (e: PointerEvent) => {
    const d = drag.current;
    if (!d || e.buttons === 0 || !svg.current) return;
    const scale = (box[2] as number) / svg.current.clientWidth;
    const [dx, dy] = [e.clientX - d.x, e.clientY - d.y];
    if (Math.hypot(dx, dy) > 6) d.moved = true;
    if (d.moved) setPan([d.pan[0] - dx * scale, d.pan[1] - dy * scale]);
  };

  return (
    <div className="game castle-roads">
      <div className="status-line">
        {players.map((p, i) => (
          <span key={p.userId} className={view.turn === i && !over ? "now" : ""}>
            <b style={{ color: seatColor(i) }}>{p.name}</b> {view.scores[i]}점{" "}
            <small>말 {view.left[i]}</small>
          </span>
        ))}
        <span>남은 타일 {view.deck}</span>
      </div>

      <div className="castle-board">
        <svg
          ref={svg}
          viewBox={box.join(" ")}
          role="img"
          aria-label="놓인 타일"
          onPointerDown={down}
          onPointerMove={move}
        >
          {view.board.map(([id, x, y, rot], i) => (
            <g key={`${x},${y}`} transform={`translate(${x * 100} ${y * 100})`}>
              <TileArtwork id={id} rot={rot} />
              <rect
                width="100"
                height="100"
                fill="none"
                stroke={i === view.board.length - 1 ? "#ffde59" : "#0003"}
                strokeWidth={i === view.board.length - 1 ? 4 : 1}
              />
            </g>
          ))}
          {[...spots].map(([key, rots]) => {
            const [x = 0, y = 0] = key.split(",").map(Number);
            const on = valid && valid[0] === x && valid[1] === y;
            return (
              <g
                key={key}
                transform={`translate(${x * 100} ${y * 100})`}
                {...press(() => choose(x, y, rots), "놓을 수 있는 자리")}
              >
                {on && view.current ? (
                  <g opacity="0.850">
                    <TileArtwork id={view.current} rot={valid[2]} />
                  </g>
                ) : (
                  <rect x="6" y="6" width="88" height="88" rx="10" className="castle-spot" />
                )}
              </g>
            );
          })}
          {view.followers.map(([seat, tile, feature]) => {
            const b = view.board[tile];
            if (!b) return null;
            const [ax, ay] = anchor(b[0], feature, b[3]);
            return (
              <Follower
                key={`${tile}-${feature}`}
                x={b[1] * 100 + ax}
                y={b[2] * 100 + ay}
                color={seatColor(seat)}
              />
            );
          })}
          {mine &&
            last &&
            view.spots.map((feature) => {
              const [ax, ay] = anchor(last[0], feature, last[3]);
              return (
                <g
                  key={feature}
                  transform={`translate(${last[1] * 100 + ax} ${last[2] * 100 + ay})`}
                  {...press(
                    () => !drag.current?.moved && void act({ type: "follower", feature }),
                    "말 놓기",
                  )}
                >
                  <circle r="10" className="follower-spot" stroke={seatColor(you)} />
                </g>
              );
            })}
        </svg>
        <div className="zoom">
          <Btn kind="plain" label="확대" onClick={() => setZoom(Math.min(4, zoom * 1.3))}>
            ＋
          </Btn>
          <Btn kind="plain" label="축소" onClick={() => setZoom(Math.max(1, zoom / 1.3))}>
            －
          </Btn>
          <Btn
            kind="plain"
            label="전체 보기"
            onClick={() => {
              setZoom(1);
              setPan([0, 0]);
            }}
          >
            ⤢
          </Btn>
        </div>
      </div>

      <div className="actions">
        {view.current && (
          <svg viewBox="0 0 100 100" className="current-tile" role="img" aria-label="놓을 타일">
            <TileArtwork id={view.current} rot={valid?.[2] ?? 0} />
          </svg>
        )}
        {mine && view.current && (
          <Btn
            disabled={!valid}
            onClick={() =>
              valid && void act({ type: "place", x: valid[0], y: valid[1], rot: valid[2] })
            }
          >
            여기에 놓기
          </Btn>
        )}
        {mine && !view.current && (
          <Btn kind="plain" onClick={() => void act({ type: "skip" })}>
            말 놓지 않기
          </Btn>
        )}
        <p className="hint">
          {over
            ? ""
            : !mine
              ? `${players[view.turn]?.name}님 차례`
              : view.current
                ? "빈칸을 누르고, 다시 누르면 돌아갑니다"
                : "말을 놓을 곳을 고르세요"}
        </p>
      </div>
    </div>
  );
}
