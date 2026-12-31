import { useState } from "react";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, Modal, press } from "../ui";

interface CardView {
  id: number;
  kind: string;
  name: string;
  effect: string;
  suit: string;
  rank: number;
}

interface HandCard extends CardView {
  needsTarget: boolean;
  targets: number[];
  playable: boolean;
  answers: boolean;
}

interface Gunman {
  character: { id: string; name: string; hp: number; ability: string };
  hp: number;
  maxHp: number;
  alive: boolean;
  role: "Sheriff" | "Deputy" | "Outlaw" | "Renegade" | null;
  hand: number;
  table: CardView[];
  distance: number;
  range: number;
}

interface View {
  players: Gunman[];
  hand: HandCard[];
  ask: { kind: string; seat: number; source: number; need: number } | null;
  open: CardView[];
  turn: number;
  phase: "draw" | "play" | "discard";
  deck: number;
  discard: CardView | null;
}

const roles: Record<string, string> = {
  Sheriff: t("wild_shootout.sheriff"),
  Deputy: t("wild_shootout.deputy"),
  Outlaw: t("wild_shootout.outlaw"),
  Renegade: t("wild_shootout.renegade"),
};

const CardArt = ({ kind }: { kind: string }) => (
  <Art id={`west-${kind.startsWith("gun") ? "gun" : kind}`} />
);

const suits: Record<string, string> = { H: "♥", D: "♦", S: "♠", C: "♣" };
const ranks: Record<number, string> = { 11: "J", 12: "Q", 13: "K", 14: "A" };

function Face({ card }: { card: CardView }) {
  const red = card.suit === "H" || card.suit === "D";
  const gear = /^(gun|barrel|mustang|scope|jail|dynamite)/.test(card.kind);
  return (
    <span className={`west-card ${gear ? "gear" : ""}`} title={card.effect}>
      <CardArt kind={card.kind} />
      <b>{card.name}</b>
      <small style={{ color: red ? "#c0392b" : "#333" }}>
        {suits[card.suit]}
        {ranks[card.rank] ?? card.rank}
      </small>
    </span>
  );
}

const asks: Record<string, string> = {
  shot: t("wild_shootout.hint_fire"),
  raid: t("wild_shootout.hint_raid"),
  duel: t("wild_shootout.hint_duel"),
  store: t("wild_shootout.hint_store"),
  peek: t("wild_shootout.hint_peek"),
};

export function WildShootout({ view, you, players, waiting, act, over }: GameProps<View>) {
  const [chosen, setChosen] = useState<number | null>(null);
  const [marked, setMarked] = useState<number[]>([]);
  const [healing, setHealing] = useState(false);
  const [from, setFrom] = useState<{ card: number; target: number } | null>(null);
  const [stealing, setStealing] = useState(false);

  const me = view.players[you];
  const awaited = waiting.includes(you) && !over;
  const asked = awaited && view.ask?.seat === you ? view.ask : null;
  const mine = awaited && !view.ask;
  const card = view.hand.find((c) => c.id === chosen) ?? null;
  const excess = Math.max(0, (me?.hand ?? 0) - (me?.hp ?? 0));
  const discarding = mine && view.phase === "discard";

  const send = async (action: Record<string, unknown>) => {
    if (!(await act(action))) return;
    setChosen(null);
    setMarked([]);
    setHealing(false);
    setFrom(null);
    setStealing(false);
  };

  const targetable = (seat: number) =>
    stealing
      ? seat !== you && view.players[seat]?.alive === true && (view.players[seat]?.hand ?? 0) > 0
      : mine && card?.needsTarget === true && card.targets.includes(seat);

  const hit = (seat: number) => {
    if (stealing) return void send({ type: "draw", from: "player", target: seat });
    if (!card) return;
    const target = view.players[seat];
    if ((card.kind === "steal" || card.kind === "drop") && target?.table.length)
      setFrom({ card: card.id, target: seat });
    else void send({ type: "play", card: card.id, target: seat });
  };

  const tapHand = (c: HandCard) => {
    if (asked) {
      if (c.answers) void send({ type: "respond", card: c.id });
      return;
    }
    if (discarding || healing) {
      const limit = healing ? 2 : excess;
      setMarked((m) =>
        m.includes(c.id) ? m.filter((x) => x !== c.id) : m.length < limit ? [...m, c.id] : m,
      );
      return;
    }
    setChosen(chosen === c.id ? null : c.id);
  };

  const hint = over
    ? ""
    : asked
      ? (asks[asked.kind] ?? "") +
        (asked.need > 1 ? t("wild_shootout.needs_missed", asked.need) : "")
      : !awaited
        ? t("wild_shootout.waiting", waiting.map((i) => players[i]?.name).join(", "))
        : stealing
          ? t("wild_shootout.hint_pickpocket")
          : view.phase === "draw"
            ? t("wild_shootout.hint_draw")
            : discarding
              ? t("wild_shootout.hint_discard", excess)
              : card
                ? card.needsTarget
                  ? card.targets.length
                    ? t("wild_shootout.hint_target")
                    : t("wild_shootout.hint_no_target")
                  : card.effect
                : t("wild_shootout.hint_play");

  return (
    <div className="game wild-shootout">
      <div className="gunmen">
        {view.players.map((g, i) => {
          const role = g.role ? roles[g.role] : null;
          const can = targetable(i);
          return (
            <div
              key={players[i]?.userId}
              {...press(can ? () => hit(i) : null, players[i]?.name)}
              className={`gunman ${waiting.includes(i) && !over ? "now" : ""} ${g.alive ? "" : "dead"} ${can ? "ok" : ""}`}
            >
              <div className="gunman-head">
                <span className="cowboy">
                  <Avatar seat={i} mood={!g.alive ? "sleep" : g.hp <= 1 ? "sad" : "idle"} />
                  <Art id="hat" className="hat" />
                </span>
                <b>{i === you ? t("common.me") : players[i]?.name}</b>
                <span className="role">
                  {g.role && <Art id={`role-${g.role}`} />}
                  {role ?? t("wild_shootout.role_unknown")}
                </span>
              </div>
              <small title={g.character.ability}>{g.character.name}</small>
              <div className="life">
                {Array.from({ length: g.maxHp }, (_, k) => (
                  <Art key={k} id={k < g.hp ? "heart" : "heart-empty"} />
                ))}
              </div>
              <small>
                {t(
                  "wild_shootout.hand_line",
                  g.hand,
                  g.range,
                  g.distance ? t("wild_shootout.distance_tag", g.distance) : "",
                )}
              </small>
              <small className="ability">{g.character.ability}</small>
              <div className="gear-row">
                {g.table.map((c) => (
                  <span key={c.id} title={c.effect} className="gear-chip">
                    <CardArt kind={c.kind} />
                    {c.name}
                  </span>
                ))}
              </div>
            </div>
          );
        })}
      </div>

      <div className="west-center">
        <span>{t("common.pile", view.deck)}</span>
        {view.discard && <Face card={view.discard} />}
        {view.open.length > 0 && (
          <div className="hand">
            {view.open.map((c) => (
              <button
                type="button"
                key={c.id}
                className={`hand-card ${asked ? "ok" : ""}`}
                disabled={!asked}
                onClick={() => void send({ type: "pick", card: c.id })}
              >
                <Face card={c} />
              </button>
            ))}
          </div>
        )}
      </div>

      <p className={`hint ${asked ? "alert" : ""}`}>{hint}</p>
      <div className="actions">
        {asked && ["shot", "raid", "duel"].includes(asked.kind) && (
          <Btn kind="danger" onClick={() => void send({ type: "take" })}>
            {t("wild_shootout.take_hit")}
          </Btn>
        )}
        {mine && view.phase === "draw" && (
          <>
            <Btn onClick={() => void send({ type: "draw" })}>{t("wild_shootout.draw")}</Btn>
            {me?.character.id === "scavenger" && view.discard && (
              <Btn kind="plain" onClick={() => void send({ type: "draw", from: "discard" })}>
                {t("wild_shootout.draw_discard", view.discard.name)}
              </Btn>
            )}
            {me?.character.id === "pickpocket" && (
              <Btn kind="plain" onClick={() => setStealing(!stealing)}>
                {t("wild_shootout.draw_from_other")}
              </Btn>
            )}
          </>
        )}
        {mine && view.phase === "play" && (
          <>
            {card && !card.needsTarget && (
              <Btn
                disabled={!card.playable}
                onClick={() => void send({ type: "play", card: card.id })}
              >
                {t("wild_shootout.use_card", card.name)}
              </Btn>
            )}
            {me?.character.id === "medic" &&
              (healing ? (
                <Btn
                  disabled={marked.length !== 2}
                  onClick={() => void send({ type: "heal", cards: marked })}
                >
                  {t("wild_shootout.medic_do")}
                </Btn>
              ) : (
                <Btn
                  kind="plain"
                  disabled={view.hand.length < 2 || me.hp >= me.maxHp}
                  onClick={() => setHealing(true)}
                >
                  {t("wild_shootout.medic_short")}
                </Btn>
              ))}
            <Btn kind="plain" onClick={() => void send({ type: "end" })}>
              {t("wild_shootout.end_turn")}
            </Btn>
          </>
        )}
        {discarding && (
          <Btn
            disabled={marked.length !== excess}
            onClick={() => void send({ type: "discard", cards: marked })}
          >
            {t("wild_shootout.discard_end")}
          </Btn>
        )}
      </div>

      <div className="hand">
        {view.hand.map((c) => {
          const usable = asked ? c.answers : discarding || healing || (mine && c.playable);
          return (
            <button
              type="button"
              key={c.id}
              className={`hand-card ${usable ? "ok" : ""} ${chosen === c.id || marked.includes(c.id) ? "picked" : ""}`}
              disabled={!awaited}
              onClick={() => tapHand(c)}
            >
              <Face card={c} />
            </button>
          );
        })}
      </div>

      {from && (
        <Modal title={t("wild_shootout.steal_title")} onClose={() => setFrom(null)}>
          <div className="numbers">
            {(view.players[from.target]?.hand ?? 0) > 0 && (
              <Btn onClick={() => void send({ type: "play", ...from })}>
                {t("wild_shootout.from_hand")}
              </Btn>
            )}
            {view.players[from.target]?.table.map((c) => (
              <Btn
                key={c.id}
                kind="plain"
                onClick={() => void send({ type: "play", ...from, pick: c.id })}
              >
                {c.name}
              </Btn>
            ))}
          </div>
        </Modal>
      )}
    </div>
  );
}
