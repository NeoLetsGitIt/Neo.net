import { useState } from "react";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, Modal } from "../ui";

interface Card {
  id: number;
  tier: number;
  points: number;
  bonus: number;
  cost: number[];
}

type Reserved = Card | { tier: number; hidden: true };

interface View {
  /** 가질 수 있는 토큰, 예약할 수 있는 카드, 같은 보석 2개를 가져가려면 남아야 하는 수, 귀족의 점수. */
  limits: { tokens: number; reserved: number; pair: number; noble: number };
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

const gemNames = [
  t("gem_merchant.diamond"),
  t("gem_merchant.sapphire"),
  t("gem_merchant.emerald"),
  t("gem_merchant.ruby"),
  t("gem_merchant.onyx"),
  t("gem_merchant.gold"),
];

const Gem = ({ color, size = 18 }: { color: number; size?: number }) => (
  <Art id={`gem-${color}`} size={size} className="gem" label={gemNames[color]} />
);

/** 귀족마다 다른 동물. */
const guests = [
  "rabbit",
  "bear",
  "cat",
  "panda",
  "fox",
  "koala",
  "penguin",
  "pig",
  "frog",
  "chick",
];

function CardFace({ card }: { card: Card }) {
  return (
    <span className={`gem-card tier${card.tier} bonus${card.bonus}`}>
      <span className="gem-card-head">
        <b>{card.points || ""}</b>
        <Gem color={card.bonus} size={32} />
      </span>
      <span className="costs">
        {card.cost.map((n, c) =>
          n > 0 ? (
            <span key={gemNames[c]} className="cost">
              <Gem color={c} size={17} />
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
  const canReserve = (view.reserved[you]?.length ?? 0) < view.limits.reserved;
  const kinds = view.bank.slice(0, 5).filter((n) => n > 0).length;
  const same = picked.length === 2 && picked[0] === picked[1];
  const ready =
    same || (picked.length === Math.min(3, kinds) && new Set(picked).size === picked.length);

  const pick = (c: number) => {
    const has = picked.filter((x) => x === c).length;
    if (has === 0 && picked.length < 3 && !same) setPicked([...picked, c]);
    else if (has === 1 && picked.length === 1 && (view.bank[c] ?? 0) >= view.limits.pair)
      setPicked([c, c]);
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
            <Art id={`${guests[n.id % guests.length]}-happy`} />
            <b>{view.limits.noble}</b>
            {n.need.map((count, c) =>
              count ? (
                <span key={gemNames[c]} className="cost">
                  <Gem color={c} size={18} />
                  {count}
                </span>
              ) : null,
            )}
          </div>
        ))}
        {view.lastRound && <span className="badge password">{t("gem_merchant.last_round")}</span>}
      </div>

      <div className="market">
        {[2, 1, 0].map((tier) => (
          <div className="market-row" key={`tier-${tier}`}>
            <button
              type="button"
              className={`gem-deck tier${tier}`}
              disabled={!free || !canReserve || !view.decks[tier]}
              onClick={() => void send({ type: "reserve", tier })}
              aria-label={t("gem_merchant.reserve_pile", tier + 1)}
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
            <Gem color={c} size={36} />
            <b>{n}</b>
            {picked.includes(c) && <em>+{picked.filter((x) => x === c).length}</em>}
          </button>
        ))}
      </div>

      <div className="actions">
        {free && picked.length > 0 && (
          <Btn disabled={!ready} onClick={() => void send({ type: "take", colors: picked })}>
            {t("gem_merchant.take_gems")}
          </Btn>
        )}
        {view.canPass && <Btn onClick={() => void send({ type: "pass" })}>{t("common.pass")}</Btn>}
        <p className="hint">
          {over
            ? ""
            : !mine
              ? t("common.turn_of", players[view.turn]?.name)
              : view.returning
                ? t("gem_merchant.hint_return", view.limits.tokens)
                : t("gem_merchant.hint_choose")}
        </p>
      </div>

      <div className="merchants">
        {players.map((p, i) => (
          <div key={p.userId} className={`merchant ${view.turn === i && !over ? "now" : ""}`}>
            <div className="merchant-head">
              <span className="who">
                <Avatar seat={i} />
                <b>{i === you ? t("common.me") : p.name}</b>
              </span>
              <strong>{t("common.points", view.scores[i])}</strong>
              <small>
                {t(
                  "gem_merchant.card_label",
                  view.cardCounts[i],
                  view.nobleCounts[i] ? t("gem_merchant.nobles_mark", view.nobleCounts[i]) : "",
                )}
              </small>
            </div>
            <div className="holdings">
              {gemNames.map((name, c) => (
                <span key={name} className="holding">
                  <Gem color={c} size={19} />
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
        <Modal
          title={t("gem_merchant.card_title", gemNames[card.bonus])}
          onClose={() => setCard(null)}
        >
          <div className="card-detail">
            <CardFace card={card} />
            <div className="form">
              <Btn
                disabled={!free || !view.buyable.includes(card.id)}
                onClick={() => void send({ type: "buy", card: card.id })}
              >
                {t("gem_merchant.buy")}
              </Btn>
              {view.market.some((row) => row.some((c) => c?.id === card.id)) && (
                <Btn
                  kind="plain"
                  disabled={!free || !canReserve}
                  onClick={() => void send({ type: "reserve", card: card.id })}
                >
                  {t("gem_merchant.reserve_with", view.bank[5] ? t("gem_merchant.plus_gold") : "")}
                </Btn>
              )}
              {!free && <small>{t("gem_merchant.on_my_turn")}</small>}
            </div>
          </div>
        </Modal>
      )}

      {mine && view.returning && (
        <Modal title={t("gem_merchant.return_title", total - view.limits.tokens)}>
          <div className="bank">
            {mineGems.map((n, c) => (
              <button
                type="button"
                key={gemNames[c]}
                className="token"
                disabled={n === 0}
                onClick={() =>
                  setBack(
                    back.map((b, i) =>
                      i !== c ? b : b < n && returned < total - view.limits.tokens ? b + 1 : 0,
                    ),
                  )
                }
              >
                <Gem color={c} size={36} />
                <b>{n - (back[c] ?? 0)}</b>
                {back[c] ? <em>-{back[c]}</em> : null}
              </button>
            ))}
          </div>
          <Btn
            disabled={returned !== total - view.limits.tokens}
            onClick={() => void send({ type: "return", gems: back })}
          >
            {t("gem_merchant.return")}
          </Btn>
        </Modal>
      )}
    </div>
  );
}
