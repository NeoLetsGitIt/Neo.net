import { useState } from "react";
import type { GameProps } from "../types";
import { Btn, Modal, seatColor } from "../ui";

interface Card {
  id: number;
  tier: number;
  points: number;
  bonus: number;
  cost: number[];
}

type Reserved = Card | { tier: number; hidden: true };

interface View {
  market: (Card | null)[][];
  decks: number[];
  nobles: { id: number; need: number[] }[];
  bank: number[];
  gems: number[][];
  bonuses: number[][];
  scores: number[];
  cardCounts: number[];
  nobleCounts: number[];
  reserved: Reserved[][];
  buyable: number[];
  canPass: boolean;
  turn: number;
  returning: boolean;
  lastRound: boolean;
}

const gemColors = ["#e9eef2", "#2f6fd0", "#2e9e5b", "#d64545", "#3a3f4a", "#e0a100"];
const gemNames = ["다이아", "사파이어", "에메랄드", "루비", "오닉스", "황금"];

function Gem({ color, size = 18 }: { color: number; size?: number }) {
  return (
    <svg
      viewBox="0 0 24 24"
      width={size}
      height={size}
      className="gem"
      role="img"
      aria-label={gemNames[color]}
    >
      {color === 5 ? (
        <circle cx="12" cy="12" r="9" fill={gemColors[5]} stroke="#8a6200" strokeWidth="1.5" />
      ) : (
        <>
          <path d="M6 4 H18 L22 10 L12 22 L2 10 Z" fill={gemColors[color]} stroke="#0005" />
          <path
            d="M2 10 H22 M6 4 L9 10 L12 22 L15 10 L18 4"
            fill="none"
            stroke="#fff8"
            strokeWidth="1"
          />
        </>
      )}
    </svg>
  );
}

function CardFace({ card }: { card: Card }) {
  return (
    <span className={`gem-card tier${card.tier} bonus${card.bonus}`}>
      <span className="gem-card-head">
        <b>{card.points || ""}</b>
        <Gem color={card.bonus} size={24} />
      </span>
      <span className="costs">
        {card.cost.map((n, c) =>
          n > 0 ? (
            <span key={gemNames[c]} className="cost">
              <Gem color={c} size={15} />
              {n}
            </span>
          ) : null,
        )}
      </span>
    </span>
  );
}

export function GemMerchant({ view, you, players, act, over }: GameProps<View>) {
  const [picked, setPicked] = useState<number[]>([]);
  const [card, setCard] = useState<Card | null>(null);
  const [back, setBack] = useState<number[]>([0, 0, 0, 0, 0, 0]);
  const mine = view.turn === you && !over;
  const free = mine && !view.returning;
  const mineGems = view.gems[you] ?? [];
  const total = mineGems.reduce((a, b) => a + b, 0);
  const returned = back.reduce((a, b) => a + b, 0);
  const canReserve = (view.reserved[you]?.length ?? 0) < 3;
  const kinds = view.bank.slice(0, 5).filter((n) => n > 0).length;
  const same = picked.length === 2 && picked[0] === picked[1];
  const ready =
    same || (picked.length === Math.min(3, kinds) && new Set(picked).size === picked.length);

  const pick = (c: number) => {
    const has = picked.filter((x) => x === c).length;
    if (has === 0 && picked.length < 3 && !same) setPicked([...picked, c]);
    else if (has === 1 && picked.length === 1 && (view.bank[c] ?? 0) >= 4) setPicked([c, c]);
    else setPicked(picked.filter((x) => x !== c));
  };

  const send = async (action: Record<string, unknown>) => {
    if (await act(action)) {
      setPicked([]);
      setCard(null);
      setBack([0, 0, 0, 0, 0, 0]);
    }
  };

  return (
    <div className="game gem-merchant">
      <div className="nobles">
        {view.nobles.map((n) => (
          <div className="noble" key={n.id}>
            <b>3</b>
            {n.need.map((count, c) =>
              count ? (
                <span key={gemNames[c]} className="cost">
                  <Gem color={c} size={14} />
                  {count}
                </span>
              ) : null,
            )}
          </div>
        ))}
        {view.lastRound && <span className="badge password">마지막 라운드</span>}
      </div>

      <div className="market">
        {[2, 1, 0].map((tier) => (
          <div className="market-row" key={`tier-${tier}`}>
            <button
              type="button"
              className={`gem-deck tier${tier}`}
              disabled={!free || !canReserve || !view.decks[tier]}
              onClick={() => void send({ type: "reserve", tier })}
              aria-label={`${tier + 1}단계 더미에서 예약`}
            >
              {"●".repeat(tier + 1)}
              <small>{view.decks[tier]}</small>
            </button>
            {view.market[tier]?.map((c, i) =>
              c ? (
                <button
                  type="button"
                  key={c.id}
                  className={`card-slot ${mine && view.buyable.includes(c.id) ? "ok" : ""}`}
                  onClick={() => setCard(c)}
                >
                  <CardFace card={c} />
                </button>
              ) : (
                <span key={`none-${i}`} className="card-slot none" />
              ),
            )}
          </div>
        ))}
      </div>

      <div className="bank">
        {view.bank.map((n, c) => (
          <button
            type="button"
            key={gemNames[c]}
            className={`token ${picked.includes(c) ? "picked" : ""}`}
            disabled={!free || c === 5 || n === 0}
            onClick={() => pick(c)}
          >
            <Gem color={c} size={30} />
            <b>{n}</b>
            {picked.includes(c) && <em>+{picked.filter((x) => x === c).length}</em>}
          </button>
        ))}
      </div>

      <div className="actions">
        {free && picked.length > 0 && (
          <Btn disabled={!ready} onClick={() => void send({ type: "take", colors: picked })}>
            보석 가져가기
          </Btn>
        )}
        {view.canPass && <Btn onClick={() => void send({ type: "pass" })}>넘기기</Btn>}
        <p className="hint">
          {over
            ? ""
            : !mine
              ? `${players[view.turn]?.name}님 차례`
              : view.returning
                ? "토큰을 10개까지 돌려놓으세요"
                : "보석을 고르거나, 카드를 눌러 사거나 예약하세요. 같은 보석을 두 번 누르면 2개입니다."}
        </p>
      </div>

      <div className="merchants">
        {players.map((p, i) => (
          <div key={p.userId} className={`merchant ${view.turn === i && !over ? "now" : ""}`}>
            <div className="merchant-head">
              <b style={{ color: seatColor(i) }}>{p.name}</b>
              <strong>{view.scores[i]}점</strong>
              <small>
                카드 {view.cardCounts[i]}
                {view.nobleCounts[i] ? ` · 귀족 ${view.nobleCounts[i]}` : ""}
              </small>
            </div>
            <div className="holdings">
              {gemNames.map((name, c) => (
                <span key={name} className="holding">
                  <Gem color={c} size={16} />
                  {view.gems[i]?.[c]}
                  {c < 5 && <small>+{view.bonuses[i]?.[c]}</small>}
                </span>
              ))}
            </div>
            {(view.reserved[i]?.length ?? 0) > 0 && (
              <div className="reserved">
                {view.reserved[i]?.map((r, k) =>
                  "hidden" in r ? (
                    <span key={`hidden-${k}`} className={`gem-deck mini tier${r.tier}`}>
                      ?
                    </span>
                  ) : (
                    <button
                      type="button"
                      key={r.id}
                      disabled={i !== you}
                      className={`card-slot mini ${i === you && view.buyable.includes(r.id) ? "ok" : ""}`}
                      onClick={() => setCard(r)}
                    >
                      <CardFace card={r} />
                    </button>
                  ),
                )}
              </div>
            )}
          </div>
        ))}
      </div>

      {card && (
        <Modal title={`${gemNames[card.bonus]} 카드`} onClose={() => setCard(null)}>
          <div className="card-detail">
            <CardFace card={card} />
            <div className="form">
              <Btn
                disabled={!free || !view.buyable.includes(card.id)}
                onClick={() => void send({ type: "buy", card: card.id })}
              >
                사기
              </Btn>
              {view.market.some((row) => row.some((c) => c?.id === card.id)) && (
                <Btn
                  kind="plain"
                  disabled={!free || !canReserve}
                  onClick={() => void send({ type: "reserve", card: card.id })}
                >
                  예약하기{view.bank[5] ? " (+황금 1)" : ""}
                </Btn>
              )}
              {!free && <small>내 차례에 할 수 있습니다.</small>}
            </div>
          </div>
        </Modal>
      )}

      {mine && view.returning && (
        <Modal title={`토큰 ${total - 10}개를 돌려놓으세요`}>
          <div className="bank">
            {mineGems.map((n, c) => (
              <button
                type="button"
                key={gemNames[c]}
                className="token"
                disabled={n === 0}
                onClick={() =>
                  setBack(
                    back.map((b, i) => (i !== c ? b : b < n && returned < total - 10 ? b + 1 : 0)),
                  )
                }
              >
                <Gem color={c} size={30} />
                <b>{n - (back[c] ?? 0)}</b>
                {back[c] ? <em>-{back[c]}</em> : null}
              </button>
            ))}
          </div>
          <Btn
            disabled={returned !== total - 10}
            onClick={() => void send({ type: "return", gems: back })}
          >
            돌려놓기
          </Btn>
        </Modal>
      )}
    </div>
  );
}
