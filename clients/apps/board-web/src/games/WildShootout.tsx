import { useState } from "react";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, Modal, press } from "../ui";

interface CardView {
  id: number;
  kind: string;
  name: string;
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
  Sheriff: "보안관",
  Deputy: "부관",
  Outlaw: "무법자",
  Renegade: "배신자",
};

const CardArt = ({ kind }: { kind: string }) => (
  <Art id={`west-${kind.startsWith("gun") ? "gun" : kind}`} />
);

const effects: Record<string, string> = {
  fire: "사거리 안의 한 사람을 쏩니다. 한 차례에 한 번.",
  missed: "총격을 피합니다.",
  beer: "생명 1 회복. 죽을 피해를 받으면 자동으로 씁니다.",
  saloon: "모두 생명 1 회복.",
  stage: "카드 두 장 뽑기.",
  bank: "카드 세 장 뽑기.",
  store: "인원수만큼 펼쳐 나부터 한 장씩 가집니다.",
  steal: "거리 1인 사람의 카드 한 장을 가져옵니다.",
  drop: "누구든 카드 한 장을 버리게 합니다.",
  duel: "번갈아 총격을 냅니다. 못 내는 쪽이 피해 1.",
  raid: "다른 모두가 총격을 내거나 피해 1.",
  gatling: "다른 모두를 쏩니다.",
  barrel: "총격을 받을 때 1/4 확률로 피합니다.",
  mustang: "다른 사람에게 거리가 1 멀어 보입니다.",
  scope: "다른 사람이 1 가깝게 보입니다.",
  jail: "차례 시작에 1/4 확률로 탈출, 아니면 한 차례 쉽니다.",
  dynamite: "차례 시작에 판정해 터지면 피해 3, 아니면 다음 사람에게.",
  gun1: "사거리 1. 총격을 몇 번이든 쓸 수 있습니다.",
  gun2: "사거리 2.",
  gun3: "사거리 3.",
  gun4: "사거리 4.",
  gun5: "사거리 5.",
};

const suits: Record<string, string> = { H: "♥", D: "♦", S: "♠", C: "♣" };
const ranks: Record<number, string> = { 11: "J", 12: "Q", 13: "K", 14: "A" };

function Face({ card }: { card: CardView }) {
  const red = card.suit === "H" || card.suit === "D";
  const gear = /^(gun|barrel|mustang|scope|jail|dynamite)/.test(card.kind);
  return (
    <span className={`west-card ${gear ? "gear" : ""}`} title={effects[card.kind]}>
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
  shot: "총격을 받았습니다! 회피하거나 피해를 받으세요",
  raid: "습격입니다! 총격 카드를 내거나 피해를 받으세요",
  duel: "결투! 총격 카드를 내거나 피해를 받으세요",
  store: "잡화점: 한 장을 고르세요",
  peek: "세 장 중 더미에 돌려놓을 한 장을 고르세요",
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
      ? (asks[asked.kind] ?? "") + (asked.need > 1 ? ` (회피 ${asked.need}장 필요)` : "")
      : !awaited
        ? `${waiting.map((i) => players[i]?.name).join(", ")}님을 기다리는 중`
        : stealing
          ? "카드를 뽑아 올 사람을 고르세요"
          : view.phase === "draw"
            ? "카드를 뽑으세요"
            : discarding
              ? `버릴 카드 ${excess}장을 고르세요`
              : card
                ? card.needsTarget
                  ? card.targets.length
                    ? "대상을 고르세요"
                    : "지금 쓸 수 있는 대상이 없습니다"
                  : (effects[card.kind] ?? "")
                : "쓸 카드를 고르거나 차례를 마치세요";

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
                <b>{i === you ? "나" : players[i]?.name}</b>
                <span className="role">
                  {g.role && <Art id={`role-${g.role}`} />}
                  {role ?? "정체 불명"}
                </span>
              </div>
              <small title={g.character.ability}>{g.character.name}</small>
              <div className="life">
                {Array.from({ length: g.maxHp }, (_, k) => (
                  <Art key={k} id={k < g.hp ? "heart" : "heart-empty"} />
                ))}
              </div>
              <small>
                손패 {g.hand} · 사거리 {g.range}
                {g.distance ? ` · 거리 ${g.distance}` : ""}
              </small>
              <small className="ability">{g.character.ability}</small>
              <div className="gear-row">
                {g.table.map((c) => (
                  <span key={c.id} title={effects[c.kind]} className="gear-chip">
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
        <span>더미 {view.deck}장</span>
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
            피해 받기
          </Btn>
        )}
        {mine && view.phase === "draw" && (
          <>
            <Btn onClick={() => void send({ type: "draw" })}>카드 뽑기</Btn>
            {me?.character.id === "scavenger" && view.discard && (
              <Btn kind="plain" onClick={() => void send({ type: "draw", from: "discard" })}>
                {view.discard.name} 가져오고 한 장 뽑기
              </Btn>
            )}
            {me?.character.id === "pickpocket" && (
              <Btn kind="plain" onClick={() => setStealing(!stealing)}>
                남의 손에서 뽑기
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
                {card.name} 쓰기
              </Btn>
            )}
            {me?.character.id === "medic" &&
              (healing ? (
                <Btn
                  disabled={marked.length !== 2}
                  onClick={() => void send({ type: "heal", cards: marked })}
                >
                  두 장 버리고 회복
                </Btn>
              ) : (
                <Btn
                  kind="plain"
                  disabled={view.hand.length < 2 || me.hp >= me.maxHp}
                  onClick={() => setHealing(true)}
                >
                  회복 능력
                </Btn>
              ))}
            <Btn kind="plain" onClick={() => void send({ type: "end" })}>
              차례 마치기
            </Btn>
          </>
        )}
        {discarding && (
          <Btn
            disabled={marked.length !== excess}
            onClick={() => void send({ type: "discard", cards: marked })}
          >
            버리고 마치기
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
        <Modal title="어떤 카드를 노릴까요?" onClose={() => setFrom(null)}>
          <div className="numbers">
            {(view.players[from.target]?.hand ?? 0) > 0 && (
              <Btn onClick={() => void send({ type: "play", ...from })}>손패에서 아무거나</Btn>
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
