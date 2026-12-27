import { useEffect, useState } from "react";
import { sound } from "../sound";
import type { GameProps } from "../types";
import { Art, Btn, Modal, press } from "../ui";
import { Quit, Sides } from "./duel";

interface View {
  board: string;
  white: number;
  turn: number;
  moves: [number, number, number][];
  last: number[];
  check: number;
  offer: number;
  ending: string | null;
}

const names: Record<string, string> = {
  p: "폰",
  n: "나이트",
  b: "비숍",
  r: "룩",
  q: "퀸",
  k: "킹",
};
/** 승격할 말과 서버의 번호. */
const promotions: [string, number][] = [
  ["q", 5],
  ["r", 4],
  ["b", 3],
  ["n", 2],
];
const pieceColor = (white: boolean) => (white ? "#fff6e6" : "#6b5a8e");
const square = (at: number) => `${"abcdefgh"[at % 8]}${Math.floor(at / 8) + 1}`;

export function Chess({ view, you, players, waiting, act, over }: GameProps<View>) {
  const [from, setFrom] = useState<number | null>(null);
  const [promote, setPromote] = useState<{ from: number; to: number } | null>(null);
  const mine = waiting.includes(you) && !over;
  const flip = view.white !== you;
  // biome-ignore lint/correctness/useExhaustiveDependencies: 판이 바뀌면 고르던 것을 버린다
  useEffect(() => {
    setFrom(null);
    setPromote(null);
    if (view.last.length) sound("pop");
  }, [view.board]);

  /** 칸의 왼쪽 위 (내 말이 아래로 오게 돌린다). */
  const spot = (at: number) => {
    const [x, y] = [at % 8, 7 - Math.floor(at / 8)];
    return flip ? { x: (7 - x) * 100, y: (7 - y) * 100 } : { x: x * 100, y: y * 100 };
  };
  const targets = new Map(view.moves.filter((m) => m[0] === from).map((m) => [m[1], m[2] === 1]));
  const movable = new Set(view.moves.map((m) => m[0]));
  const touch = (at: number) => {
    if (!mine) return null;
    if (from !== null && targets.has(at)) {
      return () =>
        targets.get(at)
          ? setPromote({ from, to: at })
          : void act({ type: "move", from, to: at, promotion: 0 });
    }
    return movable.has(at) ? () => setFrom(at === from ? null : at) : null;
  };

  const hint = over
    ? (view.ending ?? "")
    : !mine
      ? `${players[view.turn]?.name}님이 두는 중`
      : view.check >= 0
        ? "체크! 킹을 지키세요"
        : from === null
          ? "움직일 말을 고르세요"
          : "갈 칸을 고르세요";

  return (
    <div className="game chess">
      <Sides
        players={players}
        you={you}
        now={over ? [] : waiting}
        side={(i) => (i === view.white ? "백" : "흑")}
      />
      <svg viewBox="-14 -14 828 836" className="duel-board" role="img" aria-label="체스판">
        <rect x="-14" y="-14" width="828" height="836" rx="26" fill="#6f62a8" />
        <rect x="-14" y="-14" width="828" height="828" rx="26" fill="#9187c9" />
        {[...view.board].map((piece, at) => {
          const { x, y } = spot(at);
          const dark = (Math.floor(at / 8) + at) % 2 === 0;
          const onTouch = touch(at);
          return (
            <g
              key={square(at)}
              transform={`translate(${x} ${y})`}
              {...press(
                onTouch,
                `${square(at)} ${names[piece.toLowerCase()] ?? "빈칸"}${targets.has(at) ? "으로 가기" : ""}`,
              )}
            >
              <rect width="100" height="100" fill={dark ? "#b3aae0" : "#fbf6ff"} />
              {view.last.includes(at) && (
                <rect width="100" height="100" fill="#ffd95a" fillOpacity="0.55" />
              )}
              {view.check === at && (
                <rect width="100" height="100" fill="#ff5d6e" fillOpacity="0.65" />
              )}
              {from === at && (
                <rect
                  x="4"
                  y="4"
                  width="92"
                  height="92"
                  fill="none"
                  stroke="#f59a00"
                  strokeWidth="8"
                />
              )}
              {piece !== "." && (
                <Art
                  id={`chess-${piece.toLowerCase()}`}
                  color={pieceColor(piece < "a")}
                  x={6}
                  y={4}
                  size={88}
                />
              )}
              {targets.has(at) &&
                (piece === "." ? (
                  <circle cx="50" cy="50" r="17" className="can-go" />
                ) : (
                  <circle cx="50" cy="50" r="43" className="can-take" />
                ))}
            </g>
          );
        })}
      </svg>
      <p className={`hint ${mine && view.check >= 0 ? "alert" : ""}`}>{hint}</p>
      {!over && <Quit you={you} offer={view.offer} act={act} />}

      {promote && (
        <Modal title="폰을 무엇으로 바꿀까요?" onClose={() => setPromote(null)}>
          <div className="row promotions">
            {promotions.map(([id, promotion]) => (
              <Btn
                key={id}
                kind="plain"
                onClick={() => void act({ type: "move", ...promote, promotion })}
              >
                <Art id={`chess-${id}`} color={pieceColor(!flip)} size={56} />
                {names[id]}
              </Btn>
            ))}
          </div>
        </Modal>
      )}
    </div>
  );
}
