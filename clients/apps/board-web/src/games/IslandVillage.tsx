import { useEffect, useState } from "react";
import { t as say } from "../text";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, Die, Modal, press, seatColor } from "../ui";

interface Card {
  kind: string;
  name: string;
  about: string;
  count: number;
  playable: boolean;
}

interface Offer {
  give: number[];
  get: number[];
  asked: number[];
}

interface View {
  /** 값: 나무 · 벽돌 · 양털 · 밀 · 돌. */
  costs: { road: number[]; village: number[]; town: number[]; card: number[] };
  lands: [x: number, y: number, good: number, number: number][];
  corners: [number, number][];
  edges: [number, number][];
  ports: [edge: number, good: number][];
  raccoon: number;
  houses: [corner: number, seat: number, size: number][];
  roads: [edge: number, seat: number][];
  hand: number[];
  cards: Card[];
  counts: number[];
  cardCounts: number[];
  guards: number[];
  roadLengths: number[];
  scores: number[];
  goal: number;
  longest: number;
  largest: number;
  turn: number;
  phase: string;
  dice: number[];
  rolls: number;
  gains: [seat: number, good: number, count: number][];
  discard: number;
  freeRoads: number;
  deck: number;
  bank: number[];
  rates: number[];
  roadSpots: number[];
  villageSpots: number[];
  townSpots: number[];
  canCard: boolean;
  victims: [land: number, seat: number][];
  offer: Offer | null;
}

const goods = [
  say("island_village.wood"),
  say("island_village.brick"),
  say("island_village.wool"),
  say("island_village.wheat"),
  say("island_village.stone"),
];
const none = [0, 0, 0, 0, 0];
const builds: [mode: Mode, name: string][] = [
  ["road", say("island_village.road")],
  ["village", say("island_village.village")],
  ["town", say("island_village.town")],
];
type Mode = "road" | "village" | "town";
type Dialog = "trade" | "cards" | "harvest" | "gather" | null;

const Goods = ({ list, size = 24 }: { list: number[]; size?: number }) => (
  <span className="goods">
    {list.map((n, g) =>
      n > 0 ? (
        <span key={goods[g]}>
          <Art id={`good-${g}`} size={size} label={goods[g]} />
          {n > 1 && <b>{n}</b>}
        </span>
      ) : null,
    )}
  </span>
);

/** 자원마다 몇 개인지 고르는 단추들. */
function Pick(props: { value: number[]; most: number[]; onChange: (value: number[]) => void }) {
  const change = (g: number, by: number) =>
    props.onChange(props.value.map((n, i) => (i === g ? n + by : n)));
  return (
    <div className="good-pick">
      {goods.map((name, g) => (
        <div key={name}>
          <button
            type="button"
            disabled={(props.value[g] ?? 0) >= (props.most[g] ?? 0)}
            onClick={() => change(g, 1)}
            aria-label={say("island_village.one_more", name)}
          >
            <Art id={`good-${g}`} size={36} />
            <b>{props.value[g]}</b>
          </button>
          <button
            type="button"
            className="less"
            disabled={!props.value[g]}
            onClick={() => change(g, -1)}
            aria-label={say("island_village.one_less", name)}
          >
            －
          </button>
        </div>
      ))}
    </div>
  );
}

export function IslandVillage({ view, you, players, act, over }: GameProps<View>) {
  const [mode, setMode] = useState<Mode | null>(null);
  const [dialog, setDialog] = useState<Dialog>(null);
  const [raid, setRaid] = useState<number | null>(null);
  const [drop, setDrop] = useState(none);
  const mine = view.turn === you && !over;
  const main = mine && view.phase === "main" && !view.offer;
  // biome-ignore lint/correctness/useExhaustiveDependencies: 상황이 바뀌면 고르던 것을 버린다
  useEffect(() => {
    setMode(null);
    setDialog(null);
    setRaid(null);
    setDrop(none);
  }, [view.turn, view.phase, over]);
  const send = (action: Record<string, unknown>) =>
    act(action).then((ok) => {
      if (ok) {
        setMode(null);
        setDialog(null);
        setRaid(null);
      }
      return ok;
    });

  const building: Mode | null = !mine
    ? null
    : view.phase === "village"
      ? "village"
      : view.phase === "path" || view.freeRoads > 0
        ? "road"
        : mode;
  const spots = (m: Mode) =>
    m === "road" ? view.roadSpots : m === "village" ? view.villageSpots : view.townSpots;
  const corner = (c: number) => view.corners[c] ?? [0, 0];
  const ends = (e: number) => {
    const [a, b] = view.edges[e] ?? [0, 0];
    return [...corner(a), ...corner(b)] as [number, number, number, number];
  };
  const raiding = mine && view.phase === "raccoon";
  const victims = (land: number) => view.victims.filter((v) => v[0] === land).map((v) => v[1]);
  const move = (land: number) => {
    if (victims(land).length > 1) setRaid(land);
    else void send({ type: "raccoon", land });
  };
  const answering = !over && !!view.offer?.asked.includes(you);
  const enough = !!view.offer?.get.every((n, g) => (view.hand[g] ?? 0) >= n);
  const dropping = !over && view.discard > 0;
  const total = drop.reduce((a, b) => a + b, 0);

  const guide = over
    ? ""
    : dropping
      ? say("island_village.hint_discard", view.discard)
      : answering
        ? ""
        : !mine
          ? view.phase === "discard"
            ? say("island_village.hint_discarding")
            : say("common.turn_of", players[view.turn]?.name)
          : view.offer
            ? say("island_village.hint_answers")
            : view.phase === "village"
              ? say("island_village.hint_village")
              : view.phase === "path"
                ? say("island_village.hint_road")
                : view.phase === "roll"
                  ? say("island_village.hint_roll")
                  : view.phase === "discard"
                    ? say("island_village.hint_discarding")
                    : raiding
                      ? say("island_village.hint_raccoon")
                      : view.freeRoads > 0
                        ? say("island_village.hint_free_roads", view.freeRoads)
                        : mode
                          ? say("island_village.hint_build")
                          : say("island_village.hint_main");

  return (
    <div className="game island">
      <div className="status-line">
        {players.map((p, i) => (
          <span key={p.userId} className={view.turn === i && !over ? "now" : ""}>
            <Avatar seat={i} />
            <b>{say("common.points", view.scores[i])}</b>
            <small>
              {say(
                "island_village.hand_line",
                view.counts[i],
                view.cardCounts[i],
                view.longest === i && say("island_village.tag_longest"),
                view.largest === i && say("island_village.tag_largest"),
              )}
            </small>
          </span>
        ))}
        <span className="plain-chip">{say("island_village.goal", view.goal)}</span>
      </div>

      <svg
        viewBox="-500 -470 1000 940"
        className="island-board"
        role="img"
        aria-label={say("island_village.island")}
      >
        {view.ports.map(([edge, good]) => {
          const [ax, ay, bx, by] = ends(edge);
          const [x, y] = [((ax + bx) / 2) * 1.14, ((ay + by) / 2) * 1.14];
          return (
            <g key={edge}>
              <path
                d={`M${ax} ${ay} L${x} ${y} L${bx} ${by}`}
                fill="none"
                stroke="#a8652d"
                strokeWidth="7"
                strokeDasharray="12 7"
              />
              <circle cx={x} cy={y} r="31" fill="#fff6e0" stroke="#a8652d" strokeWidth="4" />
              {good >= 0 && <Art id={`good-${good}`} x={x - 16} y={y - 27} size={32} />}
              <text
                x={x}
                y={good >= 0 ? y + 22 : y + 8}
                className={good >= 0 ? "port" : "port any"}
              >
                {good >= 0 ? "2:1" : "3:1"}
              </text>
            </g>
          );
        })}
        {view.lands.map(([x, y, good, number], land) => (
          <g
            key={land}
            {...press(
              raiding && land !== view.raccoon ? () => move(land) : null,
              `${good < 0 ? say("island_village.desert") : goods[good]} ${number || ""}`,
            )}
          >
            <svg x={x - 87} y={y - 100} width="174" height="200" aria-hidden="true">
              <Art id={`land-${good < 0 ? 5 : good}`} size="100%" />
            </svg>
            {number > 0 && (
              <>
                <circle cx={x} cy={y + 22} r="29" fill="#fffaf0" stroke="#d9b98a" strokeWidth="3" />
                <text x={x} y={y + 33} className={number === 6 || number === 8 ? "hot" : ""}>
                  {number}
                </text>
              </>
            )}
            {raiding && land !== view.raccoon && (
              <circle cx={x} cy={y + 22} r="36" className="island-spot ring" />
            )}
            {land === view.raccoon && <Art id="raccoon" x={x - 38} y={y - 18} size={76} />}
          </g>
        ))}
        {view.roads.map(([edge, seat]) => {
          const [ax, ay, bx, by] = ends(edge);
          return (
            <g key={edge} strokeLinecap="round">
              <line x1={ax} y1={ay} x2={bx} y2={by} stroke="#fff" strokeWidth="25" />
              <line x1={ax} y1={ay} x2={bx} y2={by} stroke={seatColor(seat)} strokeWidth="16" />
            </g>
          );
        })}
        {view.houses.map(([c, seat, size]) => {
          const [x, y] = corner(c);
          return (
            <g key={c}>
              <circle cx={x} cy={y} r={size === 2 ? 38 : 31} fill="#fff" />
              <Art
                id={`house-${size}`}
                x={x - (size === 2 ? 33 : 28)}
                y={y - (size === 2 ? 35 : 32)}
                size={size === 2 ? 66 : 56}
                color={seatColor(seat)}
              />
            </g>
          );
        })}
        {building === "road" &&
          spots("road").map((e) => {
            const [ax, ay, bx, by] = ends(e);
            return (
              <g
                key={e}
                {...press(
                  () => void send({ type: "road", at: e }),
                  say("island_village.build_road"),
                )}
              >
                <line
                  x1={ax}
                  y1={ay}
                  x2={bx}
                  y2={by}
                  stroke="transparent"
                  strokeWidth="50"
                  pointerEvents="stroke"
                />
                <line
                  x1={ax * 0.8 + bx * 0.2}
                  y1={ay * 0.8 + by * 0.2}
                  x2={ax * 0.2 + bx * 0.8}
                  y2={ay * 0.2 + by * 0.8}
                  className="island-spot road"
                  stroke={seatColor(you)}
                />
              </g>
            );
          })}
        {(building === "village" || building === "town") &&
          spots(building).map((c) => {
            const [x, y] = corner(c);
            return (
              <g
                key={c}
                {...press(
                  () => void send({ type: building, at: c }),
                  building === "town"
                    ? say("island_village.build_town")
                    : say("island_village.build_village"),
                )}
              >
                <circle cx={x} cy={y} r="42" fill="transparent" />
                <circle
                  cx={x}
                  cy={y}
                  r={building === "town" ? 42 : 22}
                  className={`island-spot ${building === "town" ? "ring" : ""}`}
                  stroke={seatColor(you)}
                />
              </g>
            );
          })}
      </svg>

      <div className="island-news">
        {view.dice.length > 0 && (
          <span className="rolled" key={view.rolls}>
            {view.dice.map((d, i) => (
              <Die key={i} value={d} color={seatColor(view.turn)} size={34} />
            ))}
          </span>
        )}
        {view.gains.length > 0 &&
          players.map((p, i) => {
            const got = none.map((_, g) =>
              view.gains.reduce((sum, [s, k, n]) => (s === i && k === g ? sum + n : sum), 0),
            );
            return got.some((n) => n > 0) ? (
              <span key={p.userId} className="island-gain">
                <Avatar seat={i} />
                <Goods list={got} />
              </span>
            ) : null;
          })}
      </div>

      <div className="island-hand">
        {goods.map((name, g) => (
          <span key={name} className={view.hand[g] ? "" : "empty"}>
            <Art id={`good-${g}`} size={34} label={name} />
            <b>{view.hand[g]}</b>
          </span>
        ))}
      </div>

      {guide && <p className={`hint ${dropping ? "alert" : ""}`}>{guide}</p>}

      {dropping && (
        <>
          <Pick value={drop} most={total >= view.discard ? drop : view.hand} onChange={setDrop} />
          <div className="actions">
            <Btn
              disabled={total !== view.discard}
              onClick={() => void act({ type: "discard", cards: drop })}
            >
              {say("island_village.discard_progress", total, view.discard)}
            </Btn>
          </div>
        </>
      )}

      {answering && view.offer && (
        <div className="island-offer">
          <p>
            <b>{players[view.turn]?.name}</b>
            {say("island_village.offer_from")}
            <Goods list={view.offer.give} size={30} />
            {say("island_village.offer_receive")}
            <Goods list={view.offer.get} size={30} />
            {say("island_village.offer_give")}
          </p>
          <div className="actions">
            <Btn disabled={!enough} onClick={() => void act({ type: "answer", yes: true })}>
              {enough ? say("island_village.trade") : say("island_village.trade_too_few")}
            </Btn>
            <Btn kind="plain" onClick={() => void act({ type: "answer", yes: false })}>
              {say("island_village.refuse")}
            </Btn>
          </div>
        </div>
      )}

      {mine && !dropping && (
        <div className="actions">
          {view.offer && (
            <Btn kind="plain" onClick={() => void act({ type: "cancel" })}>
              {say("island_village.withdraw")}
            </Btn>
          )}
          {view.phase === "roll" && (
            <Btn onClick={() => void send({ type: "roll" })}>{say("island_village.roll")}</Btn>
          )}
          {main &&
            view.freeRoads === 0 &&
            builds.map(([m, name]) => (
              <Btn
                key={m}
                kind={mode === m ? "main" : "plain"}
                className="build"
                disabled={spots(m).length === 0}
                onClick={() => setMode(mode === m ? null : m)}
              >
                {name}
                <Goods list={view.costs[m]} size={17} />
              </Btn>
            ))}
          {main && (
            <Btn
              kind="plain"
              className="build"
              disabled={!view.canCard}
              onClick={() => void send({ type: "card" })}
            >
              {say("island_village.buy_card")}
              <Goods list={view.costs.card} size={17} />
            </Btn>
          )}
          {main && (
            <Btn kind="plain" onClick={() => setDialog("trade")}>
              {say("island_village.trade")}
            </Btn>
          )}
          {main && (
            <Btn onClick={() => void send({ type: "end" })}>{say("island_village.end_turn")}</Btn>
          )}
        </div>
      )}
      {view.cards.length > 0 && !over && (
        <div className="actions">
          {view.cards.map((card) => (
            <Btn
              key={card.kind}
              kind={card.playable ? "main" : "plain"}
              className="island-card"
              onClick={() => setDialog("cards")}
            >
              {card.name}
              {card.count > 1 ? ` ×${card.count}` : ""}
            </Btn>
          ))}
        </div>
      )}

      {raid !== null && raiding && (
        <Modal title={say("island_village.victim_title")} onClose={() => setRaid(null)}>
          <div className="actions">
            {victims(raid).map((seat) => (
              <Btn
                key={seat}
                kind="plain"
                onClick={() => void send({ type: "raccoon", land: raid, from: seat })}
              >
                <Avatar seat={seat} />
                {say("island_village.victim_goods", players[seat]?.name, view.counts[seat])}
              </Btn>
            ))}
          </div>
        </Modal>
      )}
      {dialog === "cards" && (
        <Modal title={say("island_village.my_cards")} onClose={() => setDialog(null)}>
          <ul className="island-cards">
            {view.cards.map((card) => (
              <li key={card.kind}>
                <div>
                  <b>
                    {card.name}
                    {card.count > 1 ? ` ×${card.count}` : ""}
                  </b>
                  <small>{card.about}</small>
                </div>
                {card.kind !== "treasure" && (
                  <Btn
                    disabled={!card.playable}
                    onClick={() =>
                      card.kind === "harvest" || card.kind === "gather"
                        ? setDialog(card.kind)
                        : void send({ type: "play", card: card.kind })
                    }
                  >
                    {say("island_village.use")}
                  </Btn>
                )}
              </li>
            ))}
          </ul>
          <small>{say("island_village.card_rule")}</small>
        </Modal>
      )}
      {dialog === "harvest" && (
        <Harvest
          bank={view.bank}
          onClose={() => setDialog(null)}
          onPick={(get) => void send({ type: "play", card: "harvest", get })}
        />
      )}
      {dialog === "gather" && (
        <Modal title={say("island_village.gather_title")} onClose={() => setDialog(null)}>
          <div className="good-choice">
            {goods.map((name, g) => (
              <Btn
                key={name}
                kind="plain"
                onClick={() => void send({ type: "play", card: "gather", kind: g })}
              >
                <Art id={`good-${g}`} size={36} /> {name}
              </Btn>
            ))}
          </div>
        </Modal>
      )}
      {dialog === "trade" && main && (
        <Trade view={view} onClose={() => setDialog(null)} send={send} />
      )}
    </div>
  );
}

function Harvest(props: { bank: number[]; onPick: (get: number[]) => void; onClose: () => void }) {
  const [get, setGet] = useState(none);
  const list = get.flatMap((n, g) => Array<number>(n).fill(g));
  return (
    <Modal title={say("island_village.harvest_title")} onClose={props.onClose}>
      <Pick value={get} most={list.length >= 2 ? get : props.bank} onChange={setGet} />
      <Btn disabled={list.length !== 2} onClick={() => props.onPick(list)}>
        {say("island_village.take")}
      </Btn>
    </Modal>
  );
}

function Trade(props: {
  view: View;
  onClose: () => void;
  send: (action: Record<string, unknown>) => Promise<boolean>;
}) {
  const { view, send } = props;
  const [give, setGive] = useState(none);
  const [get, setGet] = useState(none);
  const gives = give.filter((n) => n > 0).length;
  const gets = get.filter((n) => n > 0).length;
  const g = give.findIndex((n) => n > 0);
  const t = get.findIndex((n) => n > 0);
  // 한 가지를 은행 비율만큼 주고 하나를 받을 때는 은행과 바꾼다
  const bank =
    gives === 1 &&
    gets === 1 &&
    get[t] === 1 &&
    give[g] === view.rates[g] &&
    (view.bank[t] ?? 0) > 0;
  const ready = gives > 0 && gets > 0;
  return (
    <Modal title={say("island_village.trade_title")} onClose={props.onClose}>
      <b>{say("island_village.i_give")}</b>
      <Pick value={give} most={view.hand.map((n, i) => (get[i] ? 0 : n))} onChange={setGive} />
      <b>{say("island_village.i_get")}</b>
      <Pick value={get} most={give.map((n) => (n ? 0 : 9))} onChange={setGet} />
      <div className="actions">
        <Btn disabled={!ready} onClick={() => void send({ type: "offer", give, get })}>
          {say("island_village.ask_all")}
        </Btn>
        <Btn
          kind="plain"
          disabled={!bank}
          onClick={() => void send({ type: "bank", give: g, get: t })}
        >
          {say("island_village.bank_trade")}
        </Btn>
      </div>
      <small>
        {say(
          "island_village.bank_rate",
          goods.map((name, i) => say("island_village.goods_count", name, view.rates[i])).join(", "),
        )}
      </small>
    </Modal>
  );
}
