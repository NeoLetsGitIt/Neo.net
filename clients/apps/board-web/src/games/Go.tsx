import { useEffect, useState } from "react";
import { sound } from "../sound";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, Btn, hasKeyboard, press } from "../ui";
import { Quit, Sides } from "./duel";

interface View {
  size: number;
  /** 백의 덤. */
  komi: number;
  board: string;
  black: number;
  turn: number;
  phase: "size" | "play" | "count";
  ko: number;
  last: number[];
  captured: [number, number];
  dead: number[];
  agreed: boolean[];
  territory: string | null;
  score: [number, number] | null;
  count: number;
  ending: string | null;
}

/** 화점: 9줄은 다섯, 13 · 19줄은 가장자리에서 넷째 줄. */
function stars(size: number) {
  const edge = size === 9 ? 2 : 3;
  const lines = [edge, (size - 1) / 2, size - 1 - edge];
  return lines
    .flatMap((r) => lines.map((c) => [r, c] as const))
    .filter(([r, c]) => size === 19 || (r === lines[1]) === (c === lines[1]));
}

export function Go({ view, you, players, waiting, act, over }: GameProps<View>) {
  // 손가락으로는 옆자리를 누르기 쉬우니, 먼저 놓아 보고 한 번 더 눌러야 둔다
  const [ghost, setGhost] = useState<number | null>(null);
  const mine = waiting.includes(you) && !over;
  const { size, phase } = view;
  const stone = you === view.black ? "b" : "w";
  // biome-ignore lint/correctness/useExhaustiveDependencies: 판이 바뀌면 놓아 보던 돌을 치운다
  useEffect(() => {
    setGhost(null);
    if (view.last.length) sound("pop");
  }, [view.board, view.turn, phase]);

  if (phase === "size") {
    return (
      <div className="game go">
        <p className="hint">
          {mine ? t("go.size_title") : t("go.size_waiting", players[waiting[0] ?? 0]?.name)}
        </p>
        {mine && (
          <div className="actions">
            {[9, 13, 19].map((n) => (
              <Btn key={n} onClick={() => void act({ type: "size", size: n })}>
                {t("go.lines", n)}
              </Btn>
            ))}
          </div>
        )}
        <p className="hint">{t("go.size_hint")}</p>
      </div>
    );
  }

  const put = (at: number) => void act({ type: "place", at });
  const touch = (at: number) => {
    if (over) return null;
    if (phase === "count")
      return view.board[at] === "." ? null : () => void act({ type: "dead", at });
    if (!mine || view.board[at] !== ".") return null;
    return () => (hasKeyboard || ghost === at ? put(at) : setGhost(at));
  };
  const captured = (seat: number) => view.captured[seat === view.black ? 0 : 1];
  const hint = over
    ? (view.ending ?? "")
    : phase === "count"
      ? view.agreed[you]
        ? t("go.hint_waiting_agree")
        : t("go.hint_mark_dead")
      : !mine
        ? t("go.moving", players[view.turn]?.name)
        : ghost !== null
          ? t("go.hint_tap_again")
          : t("go.hint_choose");
  const end = (size - 1) * 60;

  return (
    <div className="game go">
      <Sides
        players={players}
        you={you}
        now={over ? [] : waiting}
        side={(i) => (
          <>
            <Art id={i === view.black ? "go-b" : "go-w"} size={20} />
            {t("go.captures", captured(i))}
          </>
        )}
      />
      <svg
        viewBox={`-42 -42 ${end + 84} ${end + 92}`}
        className="duel-board"
        role="img"
        aria-label={t("go.board")}
      >
        <rect x="-42" y="-42" width={end + 84} height={end + 92} rx="22" fill="#c98f45" />
        <rect x="-42" y="-42" width={end + 84} height={end + 84} rx="22" fill="#f1c67c" />
        <g stroke="#8a5a26" strokeWidth="2.5" strokeLinecap="round">
          {Array.from({ length: size }, (_, i) => i * 60).map((p) => (
            <path key={p} d={`M0 ${p} H${end} M${p} 0 V${end}`} />
          ))}
        </g>
        {stars(size).map(([r, c]) => (
          <circle key={`${r}-${c}`} cx={c * 60} cy={r * 60} r="6" fill="#8a5a26" />
        ))}
        {[...view.board].map((piece, at) => {
          const dead = view.dead.includes(at);
          const owner = view.territory?.[at];
          return (
            <g
              key={at}
              transform={`translate(${(at % size) * 60} ${Math.floor(at / size) * 60})`}
              {...press(touch(at), t("go.cell", (at % size) + 1, Math.floor(at / size) + 1))}
            >
              <rect x="-30" y="-30" width="60" height="60" fill="transparent" />
              {piece !== "." && (
                <g opacity={dead ? 0.4 : 1}>
                  <Art id={`go-${piece}`} x={-28} y={-28} size={56} />
                </g>
              )}
              {ghost === at && (
                <g opacity="0.6">
                  <Art id={`go-${stone}`} x={-28} y={-28} size={56} />
                </g>
              )}
              {view.last[0] === at && phase === "play" && (
                <circle r="9" fill={piece === "b" ? "#ffd95a" : "#f2486b"} />
              )}
              {view.ko === at && !over && (
                <rect
                  x="-12"
                  y="-12"
                  width="24"
                  height="24"
                  fill="none"
                  stroke="#f2486b"
                  strokeWidth="4"
                />
              )}
              {(owner === "b" || owner === "w") && (
                <rect
                  x="-10"
                  y="-10"
                  width="20"
                  height="20"
                  rx="4"
                  fill={owner === "b" ? "#29233a" : "#ffffff"}
                  stroke="#8a5a26"
                  strokeWidth="2"
                />
              )}
            </g>
          );
        })}
      </svg>
      {view.score && (
        <p className="go-score">
          {t("go.area_line", view.score[0], view.score[1])}
          <small>{t("go.komi_note", view.komi)}</small>
        </p>
      )}
      <p className="hint">{hint}</p>
      {!over && (
        <Quit you={you} act={act}>
          {phase === "play" ? (
            <>
              {ghost !== null && <Btn onClick={() => put(ghost)}>{t("go.place_here")}</Btn>}
              <Btn kind="plain" disabled={!mine} onClick={() => void act({ type: "pass" })}>
                {t("go.pass")}
              </Btn>
            </>
          ) : (
            <>
              <Btn disabled={view.agreed[you]} onClick={() => void act({ type: "agree" })}>
                {t("go.agree")}
              </Btn>
              <Btn kind="plain" onClick={() => void act({ type: "resume" })}>
                {t("go.resume")}
              </Btn>
            </>
          )}
        </Quit>
      )}
    </div>
  );
}
