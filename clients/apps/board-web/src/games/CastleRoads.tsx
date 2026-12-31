import { type PointerEvent, useRef, useState } from "react";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, press, seatColor } from "../ui";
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

const TileArtwork = ({ id, rot }: { id: string; rot: number }) => (
  <>
    <g transform={`rotate(${rot * 90} 50 50)`}>
      <Art id={`castle-${id}`} size={100} />
    </g>
    {tiles[id]?.monastery && <Art id="monastery" size={100} />}
  </>
);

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
            <Avatar seat={i} />
            <b>{t("common.points", view.scores[i])}</b>
            <small>{t("castle_roads.followers", view.left[i])}</small>
          </span>
        ))}
        <span className="plain-chip">{t("castle_roads.tiles_left", view.deck)}</span>
      </div>

      <div className="castle-board">
        <svg
          ref={svg}
          viewBox={box.join(" ")}
          role="img"
          aria-label={t("castle_roads.placed_tiles")}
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
                stroke={i === view.board.length - 1 ? "#ff9d1f" : "#ffffff80"}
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
                {...press(() => choose(x, y, rots), t("castle_roads.open_spots"))}
              >
                {on && view.current ? (
                  <g opacity="0.850">
                    <TileArtwork id={view.current} rot={valid[2]} />
                  </g>
                ) : (
                  <rect x="6" y="6" width="88" height="88" rx="18" className="castle-spot" />
                )}
              </g>
            );
          })}
          {view.followers.map(([seat, tile, feature]) => {
            const b = view.board[tile];
            if (!b) return null;
            const [ax, ay] = anchor(b[0], feature, b[3]);
            return (
              <Art
                key={`${tile}-${feature}`}
                id="follower"
                x={b[1] * 100 + ax - 15}
                y={b[2] * 100 + ay - 19}
                size={30}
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
                    t("castle_roads.place_follower"),
                  )}
                >
                  <circle r="10" className="follower-spot" stroke={seatColor(you)} />
                </g>
              );
            })}
        </svg>
        <div className="zoom">
          <Btn
            kind="plain"
            label={t("castle_roads.zoom_in")}
            onClick={() => setZoom(Math.min(4, zoom * 1.3))}
          >
            ＋
          </Btn>
          <Btn
            kind="plain"
            label={t("castle_roads.zoom_out")}
            onClick={() => setZoom(Math.max(1, zoom / 1.3))}
          >
            －
          </Btn>
          <Btn
            kind="plain"
            label={t("castle_roads.fit_all")}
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
          <svg
            viewBox="0 0 100 100"
            className="current-tile"
            role="img"
            aria-label={t("castle_roads.tile_to_place")}
          >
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
            {t("castle_roads.place_here")}
          </Btn>
        )}
        {mine && !view.current && (
          <Btn kind="plain" onClick={() => void act({ type: "skip" })}>
            {t("castle_roads.skip_follower")}
          </Btn>
        )}
        <p className="hint">
          {over
            ? ""
            : !mine
              ? t("common.turn_of", players[view.turn]?.name)
              : view.current
                ? t("castle_roads.hint_place")
                : t("castle_roads.hint_follower")}
        </p>
      </div>
    </div>
  );
}
