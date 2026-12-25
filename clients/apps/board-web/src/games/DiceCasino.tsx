import type { GameProps } from "../types";
import { Art, Avatar, Btn, Die, seatColor } from "../ui";

interface View {
  round: number;
  rounds: number;
  turn: number;
  casinos: number[][];
  dice: number[][];
  left: number[];
  rolled: number[] | null;
  money: number[];
  paid: [number, number, number][];
}

const billColors = [
  "",
  "#5b9c87",
  "#4d86c9",
  "#8f68cc",
  "#d9606f",
  "#c98a18",
  "#3a9c58",
  "#23929c",
  "#c2559f",
  "#db6a24",
];
/** 카지노마다 다른 문지기. */
const keepers = ["chick", "bear", "pig", "frog", "penguin", "rabbit"];

export function DiceCasino({ view, you, players, act, over }: GameProps<View>) {
  const mine = view.turn === you && !over;
  const choices = view.rolled ? [...new Set(view.rolled)] : [];
  return (
    <div className="game dice-casino">
      <div className="status-line">
        <b className="plain-chip">
          {view.round} / {view.rounds} 라운드
        </b>
        {players.map((p, i) => (
          <span key={p.userId} className={view.turn === i && !over ? "now" : ""}>
            <Avatar seat={i} />
            <b>{view.money[i]}만</b>
            <small>주사위 {view.left[i]}</small>
          </span>
        ))}
      </div>

      <div className="casinos">
        {view.casinos.map((bills, c) => {
          const can = mine && choices.includes(c + 1);
          return (
            <button
              type="button"
              key={`casino-${c + 1}`}
              className={`casino ${can ? "ok" : ""}`}
              disabled={!can}
              onClick={() => void act({ type: "place", value: c + 1 })}
              aria-label={`${c + 1}번 카지노`}
            >
              <Art id={`awning-${c + 1}`} className="awning" />
              <div className="casino-sign">
                <Die value={c + 1} size={36} />
                <Art id={`${keepers[c]}-${can ? "happy" : "idle"}`} className="keeper" />
              </div>
              <div className="bills">
                {bills.map((b, i) => (
                  <span key={`${b}-${i}`} className="bill" style={{ background: billColors[b] }}>
                    {b}만
                  </span>
                ))}
              </div>
              <div className="bets">
                {(view.dice[c] ?? []).map((n, seat) =>
                  n > 0 ? (
                    <span key={players[seat]?.userId} className="bet">
                      <Die value={c + 1} color={seatColor(seat)} size={22} />×{n}
                    </span>
                  ) : null,
                )}
              </div>
            </button>
          );
        })}
      </div>

      <div className="roll-area">
        {view.rolled ? (
          <div className="rolled" key={view.rolled.join("") + view.turn}>
            {view.rolled.map((d, i) => (
              <Die key={`${d}-${i}`} value={d} color={seatColor(view.turn)} size={50} />
            ))}
          </div>
        ) : null}
        {mine && !view.rolled && (
          <Btn onClick={() => void act({ type: "roll" })}>주사위 {view.left[you]}개 굴리기</Btn>
        )}
        <p className="hint">
          {over
            ? ""
            : mine
              ? view.rolled
                ? "놓을 카지노를 고르세요. 그 눈이 나온 주사위가 모두 갑니다."
                : ""
              : `${players[view.turn]?.name}님 차례`}
        </p>
      </div>

      {view.paid.length > 0 && (
        <p className="paid">
          지난 라운드:{" "}
          {view.paid
            .map(([c, seat, value]) => `${c}번 ${players[seat]?.name} +${value}만`)
            .join(" · ")}
        </p>
      )}
    </div>
  );
}
