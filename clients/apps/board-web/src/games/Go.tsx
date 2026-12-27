import { useEffect, useState } from "react";
import { sound } from "../sound";
import type { GameProps } from "../types";
import { Art, Btn, hasKeyboard, press } from "../ui";
import { Quit, Sides } from "./duel";

interface View {
  size: number;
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
          {mine
            ? "몇 줄 바둑을 둘까요?"
            : `${players[waiting[0] ?? 0]?.name}님이 줄 수를 고르는 중`}
        </p>
        {mine && (
          <div className="actions">
            {[9, 13, 19].map((n) => (
              <Btn key={n} onClick={() => void act({ type: "size", size: n })}>
                {n}줄
              </Btn>
            ))}
          </div>
        )}
        <p className="hint">9줄은 10분쯤 걸립니다. 폰에서는 9줄이나 13줄이 보기 편합니다.</p>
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
        ? "상대가 동의하기를 기다리는 중"
        : "죽은 돌을 눌러 표시한 뒤 동의하세요"
      : !mine
        ? `${players[view.turn]?.name}님이 두는 중`
        : ghost !== null
          ? "같은 자리를 한 번 더 누르면 둡니다"
          : "돌을 놓을 자리를 고르세요";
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
            따냄 {captured(i)}
          </>
        )}
      />
      <svg
        viewBox={`-42 -42 ${end + 84} ${end + 92}`}
        className="duel-board"
        role="img"
        aria-label="바둑판"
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
              {...press(touch(at), `${(at % size) + 1}열 ${Math.floor(at / size) + 1}행`)}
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
          흑 {view.score[0]}집 · 백 {view.score[1]}집 <small>(덤 6.5 포함)</small>
        </p>
      )}
      <p className="hint">{hint}</p>
      {!over && (
        <Quit you={you} act={act}>
          {phase === "play" ? (
            <>
              {ghost !== null && <Btn onClick={() => put(ghost)}>여기에 두기</Btn>}
              <Btn kind="plain" disabled={!mine} onClick={() => void act({ type: "pass" })}>
                한 수 쉬기
              </Btn>
            </>
          ) : (
            <>
              <Btn disabled={view.agreed[you]} onClick={() => void act({ type: "agree" })}>
                집 세기 동의
              </Btn>
              <Btn kind="plain" onClick={() => void act({ type: "resume" })}>
                이어서 두기
              </Btn>
            </>
          )}
        </Quit>
      )}
    </div>
  );
}
