import { useState } from "react";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, press, seatColor } from "../ui";
import { type Cell, snap, turned } from "./blocks";

interface View {
  size: number;
  board: number[];
  pieces: [number, number][][];
  left: number[][];
  playable: number[];
  corners: number[];
  first: boolean;
  starts: number[];
  scores: number[];
  done: boolean[];
  last: number[];
  turn: number;
}

export function CornerBlocks({ view, you, players, act, over }: GameProps<View>) {
  const [picked, setPicked] = useState<number | null>(null);
  const [turns, setTurns] = useState(0);
  const [flip, setFlip] = useState(false);
  const [at, setAt] = useState<number | null>(null);
  const { size } = view;
  const mine = view.turn === you && !over;
  const left = view.left[you] ?? [];
  const piece = picked !== null && left.includes(picked) ? picked : null;
  const shape = piece === null ? null : turned(view.pieces[piece] ?? [], turns, flip);
  const table = { size, board: view.board, corners: view.corners, seat: you };
  const ghost = shape && at !== null ? snap(table, shape, at) : null;
  const ready = mine && !!ghost?.ok;
  const xy = (cell: number): Cell => [(cell % size) * 40, Math.floor(cell / size) * 40];

  const place = () => {
    if (!ready || !ghost) return;
    void act({ type: "place", cells: ghost.cells }).then((ok) => {
      if (!ok) return;
      setPicked(null);
      setAt(null);
    });
  };

  return (
    <div className="game corner-blocks">
      <div className="status-line">
        {players.map((p, i) => (
          <span key={p.userId} className={view.turn === i && !over ? "now" : ""}>
            <Avatar seat={i} mood={view.done[i] && !over ? "sleep" : "idle"} />
            <b>{t("corner_blocks.cells", view.scores[i])}</b>
            <small>
              {view.done[i]
                ? t("corner_blocks.end")
                : t("corner_blocks.piece", view.left[i]?.length)}
            </small>
          </span>
        ))}
      </div>
      <svg viewBox={`-6 -6 ${size * 40 + 12} ${size * 40 + 12}`} className="block-board">
        <title>{t("corner_blocks.placed_pieces")}</title>
        <rect x="-6" y="-6" width={size * 40 + 12} height={size * 40 + 12} rx="14" fill="#b9a6cf" />
        {view.board.map((owner, cell) => {
          const [x, y] = xy(cell);
          const start = view.starts.indexOf(cell);
          return (
            <g
              key={cell}
              {...(mine && shape ? press(() => setAt(cell), t("corner_blocks.square", cell)) : {})}
              tabIndex={-1}
            >
              {owner > 0 ? (
                <Art id="block" x={x} y={y} size={40} color={seatColor(owner - 1)} />
              ) : (
                <rect x={x + 1} y={y + 1} width="38" height="38" rx="6" fill="#f4edfa" />
              )}
              {owner === 0 && start >= 0 && (
                <circle cx={x + 20} cy={y + 20} r="12" fill={seatColor(start)} fillOpacity="0.55" />
              )}
              {owner === 0 && view.corners.includes(cell) && (
                <circle cx={x + 20} cy={y + 20} r="6" fill={seatColor(you)} />
              )}
            </g>
          );
        })}
        {view.last.map((cell) => {
          const [x, y] = xy(cell);
          return (
            <circle key={cell} cx={x + 20} cy={y + 20} r="5" fill="#ffffff" pointerEvents="none" />
          );
        })}
        {ghost && (
          <g pointerEvents="none" opacity={ghost.ok ? 0.9 : 0.55}>
            {ghost.cells.map((cell) => {
              const [x, y] = xy(cell);
              return (
                <g key={cell}>
                  <Art id="block" x={x} y={y} size={40} color={seatColor(you)} />
                  <rect
                    x={x + 2}
                    y={y + 2}
                    width="36"
                    height="36"
                    rx="7"
                    fill="none"
                    stroke={ghost.ok ? "#ffffff" : "#3a2b40"}
                    strokeWidth="4"
                  />
                </g>
              );
            })}
          </g>
        )}
      </svg>

      <p className={`hint ${ghost && !ghost.ok ? "alert" : ""}`}>
        {over
          ? ""
          : view.done[you]
            ? t("corner_blocks.hint_stuck")
            : !mine
              ? t("common.turn_of", players[view.turn]?.name)
              : piece === null
                ? t("corner_blocks.hint_choose")
                : at === null
                  ? view.first
                    ? t("corner_blocks.hint_start")
                    : t("corner_blocks.hint_corner")
                  : ready
                    ? t("corner_blocks.hint_ok")
                    : t("corner_blocks.hint_bad")}
      </p>
      {mine && (
        <div className="actions">
          <Btn kind="plain" disabled={!shape} onClick={() => setTurns((turns + 1) % 4)}>
            {t("corner_blocks.rotate")}
          </Btn>
          <Btn kind="plain" disabled={!shape} onClick={() => setFlip(!flip)}>
            {t("corner_blocks.flip")}
          </Btn>
          <Btn disabled={!ready} onClick={place}>
            {t("corner_blocks.place")}
          </Btn>
        </div>
      )}
      {!over && (
        <div className="block-tray">
          {[...left].reverse().map((id) => {
            const cells = turned(
              view.pieces[id] ?? [],
              id === piece ? turns : 0,
              id === piece && flip,
            );
            const wide = Math.max(...cells.map((c) => c[0])) + 1;
            const tall = Math.max(...cells.map((c) => c[1])) + 1;
            return (
              <button
                type="button"
                key={id}
                className={id === piece ? "picked" : ""}
                disabled={mine && !view.playable.includes(id)}
                aria-label={t("corner_blocks.piece_label", cells.length, id)}
                onClick={() => {
                  setPicked(id);
                  if (id !== piece) {
                    setTurns(0);
                    setFlip(false);
                  }
                }}
              >
                <svg viewBox={`${(wide - 5) * 20} ${(tall - 5) * 20} 200 200`} aria-hidden="true">
                  {cells.map(([x, y]) => (
                    <Art
                      key={`${x},${y}`}
                      id="block"
                      x={x * 40}
                      y={y * 40}
                      size={40}
                      color={seatColor(you)}
                    />
                  ))}
                </svg>
              </button>
            );
          })}
        </div>
      )}
    </div>
  );
}
