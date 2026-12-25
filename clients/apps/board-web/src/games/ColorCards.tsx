import { useState } from "react";
import type { GameProps } from "../types";
import { Btn, Modal, press, seatColor } from "../ui";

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
  r: "#d64545",
  y: "#e8b012",
  g: "#2e9e5b",
  b: "#2f6fd0",
  w: "#2a2f38",
};
const colorNames: Record<string, string> = { r: "빨강", y: "노랑", g: "초록", b: "파랑" };
const symbols: Record<string, string> = { S: "⊘", R: "⇄", D: "+2" };

function Card({ card, tint, small }: { card: string; tint?: string; small?: boolean }) {
  const wild = card[0] === "w";
  const label = wild ? (card === "wD" ? "+4" : "★") : (symbols[card[1] ?? ""] ?? card[1]);
  return (
    <svg className={`color-card ${small ? "small" : ""}`} viewBox="0 0 60 90" aria-hidden="true">
      <rect x="1" y="1" width="58" height="88" rx="9" fill="#fff" stroke="#0002" />
      <rect x="5" y="5" width="50" height="80" rx="6" fill={colors[tint ?? card[0] ?? "w"]} />
      {wild && (
        <g transform="translate(30 45)">
          {["r", "y", "b", "g"].map((c, i) => (
            <path
              key={c}
              d="M0 0 V-22 A22 22 0 0 1 22 0 Z"
              fill={colors[c]}
              transform={`rotate(${i * 90})`}
            />
          ))}
          <circle r="13" fill="#2a2f38" />
        </g>
      )}
      {!wild && <path d="M8 62 Q30 36 52 28 V20 Q30 28 8 54 Z" fill="#ffffff2e" />}
      <text
        x="30"
        y={wild ? 51 : 57}
        fontSize={wild ? 17 : 34}
        fontWeight="800"
        textAnchor="middle"
        fill="#fff"
      >
        {label}
      </text>
      <text x="12" y="20" fontSize="12" fontWeight="700" textAnchor="middle" fill="#fff">
        {label}
      </text>
    </svg>
  );
}

export function ColorCards({ view, you, players, act, over }: GameProps<View>) {
  const [wild, setWild] = useState<string | null>(null);
  const mine = view.turn === you && !over;
  const play = (card: string) =>
    card[0] === "w" ? setWild(card) : void act({ type: "play", card });

  return (
    <div className="game color-cards">
      <div className="opponents">
        {players.map((p, i) =>
          i === you ? null : (
            <div key={p.userId} className={`opponent ${view.turn === i && !over ? "now" : ""}`}>
              <b style={{ color: seatColor(i) }}>{p.name}</b>
              <span className="count">{view.counts[i]}장</span>
              {view.counts[i] === 1 && (
                <em>{view.called[i] ? "한 장!" : view.forgot === i ? "외치지 않음" : ""}</em>
              )}
            </div>
          ),
        )}
      </div>

      <div className="piles">
        <button
          type="button"
          className="deck-back"
          disabled={!mine || view.drawn !== null}
          onClick={() => void act({ type: "draw" })}
        >
          뽑기
          <small>{view.deck}</small>
        </button>
        <div className="top-card" key={view.top}>
          <Card card={view.top} />
        </div>
        <div className="current-color">
          <i style={{ background: colors[view.color] }} />
          {colorNames[view.color]}
          <span className="direction">{view.dir > 0 ? "→" : "←"}</span>
        </div>
      </div>

      <div className="actions">
        {(view.hand.length === 1 && view.forgot === you) || (mine && view.hand.length === 2) ? (
          <Btn
            className={view.called[you] ? "" : "pulse"}
            disabled={view.called[you]}
            onClick={() => void act({ type: "call" })}
          >
            {view.called[you] ? "외쳤습니다" : "한 장!"}
          </Btn>
        ) : null}
        {view.forgot >= 0 && view.forgot !== you && !over && (
          <Btn kind="danger" className="pulse" onClick={() => void act({ type: "catch" })}>
            {players[view.forgot]?.name} 잡기!
          </Btn>
        )}
        {mine && view.drawn && (
          <Btn kind="plain" onClick={() => void act({ type: "pass" })}>
            내지 않고 넘기기
          </Btn>
        )}
        <p className="hint">
          {over
            ? ""
            : mine
              ? view.playable.length
                ? "낼 카드를 고르세요"
                : "낼 카드가 없습니다. 뽑으세요"
              : `${players[view.turn]?.name}님 차례`}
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
        <Modal title="어떤 색으로 바꿀까요?" onClose={() => setWild(null)}>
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
