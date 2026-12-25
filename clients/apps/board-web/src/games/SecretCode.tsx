import { useState } from "react";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, Modal } from "../ui";

interface TileView {
  black: boolean;
  open: boolean;
  number: number | null;
  fresh: boolean;
}

interface View {
  rows: TileView[][];
  loose: boolean[];
  looseCounts: number[];
  poolBlack: number;
  poolWhite: number;
  turn: number;
  phase: "setup" | "draw" | "place" | "guess" | "more" | "penalty";
  lastGuess: [number, number, number, number, number] | null;
}

const face = (n: number | null) => (n === null ? "?" : n < 0 ? "–" : String(n));

export function SecretCode({ view, you, players, waiting, act, over }: GameProps<View>) {
  const [target, setTarget] = useState<{ seat: number; index: number } | null>(null);
  const mine = waiting.includes(you) && !over;
  const guessing = mine && (view.phase === "guess" || view.phase === "more");
  const placing =
    mine && (view.phase === "setup" || view.phase === "place") && view.loose.length > 0;
  const others = players.map((_, i) => i).filter((i) => i !== you);

  const hint = over
    ? ""
    : !mine
      ? `${waiting.map((i) => players[i]?.name).join(", ")}님을 기다리는 중`
      : {
          setup: "조커를 놓을 자리를 고르세요",
          place: "뽑은 조커를 놓을 자리를 고르세요",
          draw: "뽑을 타일 색을 고르세요",
          guess: "상대의 숨은 타일을 골라 숫자를 맞혀 보세요",
          more: "정답! 더 추리하거나 멈추세요",
          penalty: "틀렸습니다. 공개할 내 타일을 고르세요",
        }[view.phase];

  const row = (seat: number) => (
    <div key={players[seat]?.userId} className={`code-row ${view.turn === seat ? "now" : ""}`}>
      <span className="who">
        <Avatar seat={seat} mood={view.lastGuess?.[0] === seat ? "happy" : "idle"} />
        <b>{seat === you ? "나" : players[seat]?.name}</b>
        {(view.looseCounts[seat] ?? 0) > 0 ? " (조커 놓는 중)" : ""}
      </span>
      <div className="code-tiles">
        {seat === you && placing && <Gap index={0} act={act} />}
        {view.rows[seat]?.map((t, index) => {
          const pick =
            seat !== you && guessing && !t.open
              ? () => setTarget({ seat, index })
              : seat === you && mine && view.phase === "penalty" && !t.open
                ? () => void act({ type: "reveal", index })
                : undefined;
          const guessed = view.lastGuess?.[1] === seat && view.lastGuess[2] === index;
          return (
            <span key={`tile-${index}`} className="code-slot">
              <button
                type="button"
                disabled={!pick}
                onClick={pick}
                className={`code-tile ${t.black ? "black" : "white"} ${t.open ? "open" : ""} ${t.fresh ? "fresh" : ""} ${pick ? "ok" : ""} ${guessed ? "guessed" : ""}`}
              >
                <Art id={`code-${t.black ? "black" : "white"}${t.open ? "-open" : ""}`} />
                <span>{face(t.number)}</span>
              </button>
              {seat === you && placing && <Gap index={index + 1} act={act} />}
            </span>
          );
        })}
      </div>
    </div>
  );

  return (
    <div className="game secret-code">
      {others.map(row)}
      <div className="code-center">
        <button
          type="button"
          className="pool black"
          disabled={!mine || view.phase !== "draw" || !view.poolBlack}
          onClick={() => void act({ type: "draw", black: true })}
        >
          <Art id="code-black" />
          검은 타일<small>{view.poolBlack}</small>
        </button>
        <button
          type="button"
          className="pool white"
          disabled={!mine || view.phase !== "draw" || !view.poolWhite}
          onClick={() => void act({ type: "draw", black: false })}
        >
          <Art id="code-white" />흰 타일<small>{view.poolWhite}</small>
        </button>
        {mine && view.phase === "more" && (
          <Btn onClick={() => void act({ type: "stop" })}>여기서 멈추기</Btn>
        )}
      </div>
      <p className="hint">{hint}</p>
      {row(you)}

      {target && (
        <Modal
          title={`${players[target.seat]?.name}의 ${target.index + 1}번째 타일은?`}
          onClose={() => setTarget(null)}
        >
          <div className="numbers">
            {[...Array(12).keys(), -1].map((n) => (
              <Btn
                key={n}
                kind="plain"
                onClick={() => {
                  void act({ type: "guess", ...target, number: n });
                  setTarget(null);
                }}
              >
                {n < 0 ? "조커 –" : n}
              </Btn>
            ))}
          </div>
        </Modal>
      )}
    </div>
  );
}

function Gap({ index, act }: { index: number; act: GameProps<View>["act"] }) {
  return (
    <button
      type="button"
      className="gap"
      onClick={() => void act({ type: "place", index })}
      aria-label={`${index + 1}번째 자리`}
    >
      ▾
    </button>
  );
}
