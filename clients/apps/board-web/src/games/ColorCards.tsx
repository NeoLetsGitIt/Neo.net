import { type CSSProperties, useEffect, useState } from "react";
import { sound } from "../sound";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, Modal, press } from "../ui";

interface View {
  hand: string[];
  playable: string[];
  counts: number[];
  top: string;
  color: string;
  deck: number;
  turn: number;
  dir: number;
  drawn: string | null;
  called: boolean[];
  forgot: number;
}

const colors: Record<string, string> = {
  r: "#f2495c",
  y: "#f5b01c",
  g: "#2fa862",
  b: "#3d87f0",
  w: "#5a4391",
};
const colorNames: Record<string, string> = {
  r: t("color_cards.red"),
  y: t("color_cards.yellow"),
  g: t("color_cards.green"),
  b: t("color_cards.blue"),
};

function Card({ card }: { card: string }) {
  const kind = card[1] ?? "";
  const mark = kind === "S" ? "card-skip" : kind === "R" ? "card-turn" : null;
  const label = card === "wD" ? "+4" : card[0] === "w" || mark ? "" : kind === "D" ? "+2" : kind;
  const base = card[0] === "w" ? (card === "wD" ? "card-wild4" : "card-wild") : "card-base";
  return (
    <svg className="color-card" viewBox="0 0 80 120" aria-hidden="true">
      <Art id={base} color={colors[card[0] ?? "w"]} />
      {mark && (
        <>
          <Art id={mark} x={18} y={36} size={44} />
          <Art id={mark} x={8} y={8} size={16} />
        </>
      )}
      <g fill="#fff" textAnchor="middle" fontWeight="900">
        <text
          x="40"
          y={card === "wD" ? 66 : 74}
          fontSize={label.length > 1 ? (card === "wD" ? 25 : 38) : 48}
          stroke="#4a335055"
          strokeWidth="4"
          paintOrder="stroke"
        >
          {label}
        </text>
        <text x="17" y="24" fontSize="15">
          {label}
        </text>
      </g>
    </svg>
  );
}

export function ColorCards({ view, you, players, act, over }: GameProps<View>) {
  const [wild, setWild] = useState<string | null>(null);
  const mine = view.turn === you && !over;
  // biome-ignore lint/correctness/useExhaustiveDependencies: 바닥 카드가 바뀔 때마다 낸 소리
  useEffect(() => sound("pop"), [view.top]);
  const play = (card: string) =>
    card[0] === "w" ? setWild(card) : void act({ type: "play", card });

  return (
    <div className="game color-cards">
      <div className="opponents">
        {players.map((p, i) =>
          i === you ? null : (
            <div key={p.userId} className={`opponent ${view.turn === i && !over ? "now" : ""}`}>
              <span className="who">
                <Avatar seat={i} mood={view.counts[i] === 1 ? "happy" : "idle"} />
                <b>{p.name}</b>
              </span>
              <span className="fan">
                {Array.from({ length: Math.min(view.counts[i] ?? 0, 7) }, (_, k) => (
                  <Art key={k} id="card-back" />
                ))}
                <b>{view.counts[i]}</b>
              </span>
              {view.counts[i] === 1 && (
                <em>
                  {view.called[i]
                    ? t("color_cards.one_card")
                    : view.forgot === i
                      ? t("color_cards.not_called")
                      : ""}
                </em>
              )}
            </div>
          ),
        )}
      </div>

      <div className="piles" style={{ "--now": colors[view.color] } as CSSProperties}>
        <button
          type="button"
          className="deck-back"
          disabled={!mine || view.drawn !== null}
          onClick={() => void act({ type: "draw" })}
        >
          <Art id="card-back" />
          <span>{t("color_cards.draw", view.deck)}</span>
        </button>
        <div className="top-card" key={view.top}>
          <Card card={view.top} />
        </div>
        <div className="current-color">
          <i style={{ background: colors[view.color] }} />
          {colorNames[view.color]}
          <Art id="arrow" className={`direction ${view.dir > 0 ? "" : "back"}`} />
        </div>
      </div>

      <div className="actions">
        {(view.hand.length === 1 && view.forgot === you) || (mine && view.hand.length === 2) ? (
          <Btn
            className={view.called[you] ? "" : "pulse"}
            disabled={view.called[you]}
            onClick={() => void act({ type: "call" })}
          >
            {view.called[you] ? t("color_cards.did_call") : t("color_cards.one_card")}
          </Btn>
        ) : null}
        {view.forgot >= 0 && view.forgot !== you && !over && (
          <Btn kind="danger" className="pulse" onClick={() => void act({ type: "catch" })}>
            {t("color_cards.catch", players[view.forgot]?.name)}
          </Btn>
        )}
        {mine && view.drawn && (
          <Btn kind="plain" onClick={() => void act({ type: "pass" })}>
            {t("color_cards.pass")}
          </Btn>
        )}
        <p className="hint">
          {over
            ? ""
            : mine
              ? view.playable.length
                ? t("color_cards.hint_choose")
                : t("color_cards.hint_draw")
              : t("common.turn_of", players[view.turn]?.name)}
        </p>
      </div>

      <div className="hand">
        {view.hand.map((card, i) => {
          const ok = mine && view.playable.includes(card);
          return (
            <button
              type="button"
              key={`${card}-${i}`}
              className={`hand-card ${ok ? "ok" : ""}`}
              disabled={!ok}
              onClick={() => play(card)}
              aria-label={card}
            >
              <Card card={card} />
            </button>
          );
        })}
      </div>

      {wild && (
        <Modal title={t("color_cards.color_title")} onClose={() => setWild(null)}>
          <div className="wild-colors">
            {["r", "y", "g", "b"].map((c) => (
              <div
                key={c}
                {...press(() => {
                  void act({ type: "play", card: wild, color: c });
                  setWild(null);
                }, colorNames[c])}
                className="wild-color"
                style={{ background: colors[c], cursor: "pointer" }}
              >
                {colorNames[c]}
              </div>
            ))}
          </div>
        </Modal>
      )}
    </div>
  );
}
