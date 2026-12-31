import { useEffect, useState } from "react";
import { sound } from "../sound";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, Btn, press } from "../ui";
import { Quit, Sides } from "./duel";

interface View {
  board: string;
  cho: number;
  turn: number;
  phase: "han" | "cho" | "play";
  moves: [number, number][];
  last: number[];
  check: number;
  facing: boolean;
  canPass: boolean;
  points: [number, number];
  count: number;
  offer: number;
  ending: string | null;
}

const isCho = (piece: string) => piece < "a";
const letters: Record<string, string> = {
  G: t("janggi.guard"),
  R: t("janggi.chariot"),
  C: t("janggi.cannon"),
  H: t("janggi.horse"),
  E: t("janggi.elephant"),
};
const label = (piece: string) =>
  ({
    K: t("janggi.cho"),
    k: t("janggi.han"),
    P: t("janggi.soldier_cho"),
    p: t("janggi.soldier_han"),
  })[piece] ??
  letters[piece.toUpperCase()] ??
  "";
const colors = { cho: "#14795d", han: "#cf2f48" };
/** 궁과 차 · 포 · 마 · 상, 사 · 졸은 크기가 다르다. */
const sizeOf = (piece: string) =>
  ({ K: 104, G: 76, P: 76 })[piece.toUpperCase() as "K" | "G" | "P"] ?? 92;

const setups = ["HEHE", "EHEH", "HEEH", "EHHE"];
const spell = (order: string) => [...order].map((c) => letters[c]).join("");
const palace = "M300 0 L500 200 M500 0 L300 200 M300 700 L500 900 M500 700 L300 900";

export function Janggi({ view, you, players, waiting, act, over }: GameProps<View>) {
  const [from, setFrom] = useState<number | null>(null);
  const mine = waiting.includes(you) && !over;
  const flip = view.cho !== you;
  // biome-ignore lint/correctness/useExhaustiveDependencies: 판이 바뀌면 고르던 것을 버린다
  useEffect(() => {
    setFrom(null);
    if (view.last.length) sound("pop");
  }, [view.board]);

  /** 교차점 (내 진영이 아래로 오게 돌린다). */
  const spot = (at: number) => {
    const [x, y] = [at % 9, Math.floor(at / 9)];
    return flip ? { x: (8 - x) * 100, y: (9 - y) * 100 } : { x: x * 100, y: y * 100 };
  };
  const targets = new Set(view.moves.filter((m) => m[0] === from).map((m) => m[1]));
  const movable = new Set(view.moves.map((m) => m[0]));
  const touch = (at: number) => {
    if (!mine) return null;
    if (from !== null && targets.has(at)) return () => void act({ type: "move", from, to: at });
    return movable.has(at) ? () => setFrom(at === from ? null : at) : null;
  };

  const choosing = view.phase !== "play";
  const hint = over
    ? (view.ending ?? "")
    : !mine
      ? t(
          "janggi.waiting",
          players[view.turn]?.name,
          choosing ? t("janggi.doing_setup") : t("janggi.doing_move"),
        )
      : choosing
        ? t("janggi.hint_setup")
        : view.check >= 0
          ? t("janggi.hint_check")
          : view.facing
            ? t("janggi.hint_facing")
            : from === null
              ? t("janggi.hint_choose")
              : t("janggi.hint_target");

  return (
    <div className="game janggi">
      <Sides
        players={players}
        you={you}
        now={over ? [] : waiting}
        side={(i) =>
          i === view.cho
            ? t("janggi.cho_points", view.points[0])
            : t("janggi.han_points", view.points[1])
        }
      />
      <svg
        viewBox="-60 -60 920 1028"
        className="duel-board"
        role="img"
        aria-label={t("janggi.board")}
      >
        <rect x="-60" y="-60" width="920" height="1028" rx="30" fill="#c98344" />
        <rect x="-60" y="-60" width="920" height="1018" rx="30" fill="#f3c582" />
        <g stroke="#9a6430" strokeWidth="3.5" fill="none" strokeLinecap="round">
          {Array.from({ length: 10 }, (_, i) => `M0 ${i * 100} H800`).map((d) => (
            <path key={d} d={d} />
          ))}
          {Array.from({ length: 9 }, (_, i) => `M${i * 100} 0 V900`).map((d) => (
            <path key={d} d={d} />
          ))}
          <path d={palace} />
        </g>
        {[...view.board].map((piece, at) => {
          const { x, y } = spot(at);
          const size = sizeOf(piece);
          const color = isCho(piece) ? colors.cho : colors.han;
          return (
            <g
              key={at}
              transform={`translate(${x} ${y})`}
              {...press(
                touch(at),
                t(
                  "janggi.cell",
                  (at % 9) + 1,
                  Math.floor(at / 9) + 1,
                  label(piece) || t("janggi.empty"),
                  targets.has(at) ? t("janggi.go_here") : "",
                ),
              )}
            >
              <rect x="-50" y="-50" width="100" height="100" fill="transparent" />
              {view.last.includes(at) && <circle r="52" fill="#ffe45a" fillOpacity="0.75" />}
              {view.check === at && <circle r="58" fill="#ff5d6e" fillOpacity="0.75" />}
              {piece !== "." && (
                <>
                  <Art id="janggi-piece" color={color} x={-size / 2} y={-size / 2} size={size} />
                  <text
                    y={size * 0.13}
                    textAnchor="middle"
                    fontSize={size * 0.5}
                    fontWeight="900"
                    fill={color}
                  >
                    {label(piece)}
                  </text>
                </>
              )}
              {from === at && (
                <circle r="50" fill="none" stroke="#f59a00" strokeWidth="8" pointerEvents="none" />
              )}
              {targets.has(at) &&
                (piece === "." ? (
                  <circle r="18" className="can-go" />
                ) : (
                  <circle r="50" className="can-take" />
                ))}
            </g>
          );
        })}
      </svg>
      <p className={`hint ${mine && view.check >= 0 ? "alert" : ""}`}>{hint}</p>
      {mine && choosing && (
        <div className="actions">
          {setups.map((order) => (
            <Btn key={order} onClick={() => void act({ type: "setup", order })}>
              {spell(order)}
            </Btn>
          ))}
        </div>
      )}
      {!over && (
        <Quit you={you} offer={view.offer} act={act}>
          {!choosing && (
            <Btn
              kind="plain"
              disabled={!mine || !view.canPass}
              onClick={() => void act({ type: "pass" })}
            >
              {t("janggi.pass")}
            </Btn>
          )}
        </Quit>
      )}
    </div>
  );
}
