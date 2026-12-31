import { t } from "../text";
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
        <b className="plain-chip">{t("dice_casino.round", view.round, view.rounds)}</b>
        {players.map((p, i) => (
          <span key={p.userId} className={view.turn === i && !over ? "now" : ""}>
            <Avatar seat={i} />
            <b>{t("dice_casino.money", view.money[i])}</b>
            <small>{t("dice_casino.dice_left", view.left[i])}</small>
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
              aria-label={t("dice_casino.casino", c + 1)}
            >
              <Art id={`awning-${c + 1}`} className="awning" />
              <div className="casino-sign">
                <Die value={c + 1} size={36} />
                <Art id={`${keepers[c]}-${can ? "happy" : "idle"}`} className="keeper" />
              </div>
              <div className="bills">
                {bills.map((b, i) => (
                  <span key={`${b}-${i}`} className="bill" style={{ background: billColors[b] }}>
                    {t("dice_casino.money", b)}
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
          <Btn onClick={() => void act({ type: "roll" })}>
            {t("dice_casino.roll", view.left[you])}
          </Btn>
        )}
        <p className="hint">
          {over
            ? ""
            : mine
              ? view.rolled
                ? t("dice_casino.hint_choose")
                : ""
              : t("common.turn_of", players[view.turn]?.name)}
        </p>
      </div>

      {view.paid.length > 0 && (
        <p className="paid">
          {t(
            "dice_casino.last_round",
            view.paid
              .map(([c, seat, value]) =>
                t("dice_casino.payout_line", c, players[seat]?.name, value),
              )
              .join(" · "),
          )}
        </p>
      )}
    </div>
  );
}
