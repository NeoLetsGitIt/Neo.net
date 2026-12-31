import { useEffect, useState } from "react";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, Die, Modal, press, seatColor } from "../ui";

interface Card {
  kind: string;
  name: string;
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

const goods = ["나무", "벽돌", "양털", "밀", "돌"];
const none = [0, 0, 0, 0, 0];
const builds: [mode: Mode, name: string][] = [
  ["road", "길"],
  ["village", "마을"],
  ["town", "읍내"],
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
            aria-label={`${name} 하나 더`}
          >
            <Art id={`good-${g}`} size={36} />
            <b>{props.value[g]}</b>
          </button>
          <button
            type="button"
            className="less"
            disabled={!props.value[g]}
            onClick={() => change(g, -1)}
            aria-label={`${name} 하나 빼기`}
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
      ? `자원이 너무 많습니다. ${view.discard}개를 버리세요`
      : answering
        ? ""
        : !mine
          ? view.phase === "discard"
            ? "자원을 버리는 사람을 기다립니다"
            : `${players[view.turn]?.name}님 차례`
          : view.offer
            ? "답을 기다립니다"
            : view.phase === "village"
              ? "마을을 놓을 자리를 누르세요"
              : view.phase === "path"
                ? "마을에 이어 길을 놓으세요"
                : view.phase === "roll"
                  ? "주사위를 굴리세요"
                  : view.phase === "discard"
                    ? "자원을 버리는 사람을 기다립니다"
                    : raiding
                      ? "너구리를 보낼 땅을 누르세요"
                      : view.freeRoads > 0
                        ? `공짜 길 ${view.freeRoads}개를 놓으세요`
                        : mode
                          ? "반짝이는 자리를 누르세요"
                          : "짓거나 바꾸고, 다 했으면 차례를 마치세요";

  return (
    <div className="game island">
      <div className="status-line">
        {players.map((p, i) => (
          <span key={p.userId} className={view.turn === i && !over ? "now" : ""}>
            <Avatar seat={i} />
            <b>{view.scores[i]}점</b>
            <small>
              자원 {view.counts[i]} · 카드 {view.cardCounts[i]}
              {view.longest === i && " · 긴 길"}
              {view.largest === i && " · 파수대"}
            </small>
          </span>
        ))}
        <span className="plain-chip">목표 {view.goal}점</span>
      </div>

      <svg viewBox="-500 -470 1000 940" className="island-board" role="img" aria-label="섬">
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
              `${good < 0 ? "모래밭" : goods[good]} ${number || ""}`,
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
              <g key={e} {...press(() => void send({ type: "road", at: e }), "길 놓기")}>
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
                  building === "town" ? "읍내로 키우기" : "마을 놓기",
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
              {total} / {view.discard} 버리기
            </Btn>
          </div>
        </>
      )}

      {answering && view.offer && (
        <div className="island-offer">
          <p>
            <b>{players[view.turn]?.name}</b>님의 교환: <Goods list={view.offer.give} size={30} />{" "}
            받고 <Goods list={view.offer.get} size={30} /> 주기
          </p>
          <div className="actions">
            <Btn disabled={!enough} onClick={() => void act({ type: "answer", yes: true })}>
              {enough ? "바꾸기" : "자원이 모자랍니다"}
            </Btn>
            <Btn kind="plain" onClick={() => void act({ type: "answer", yes: false })}>
              싫어요
            </Btn>
          </div>
        </div>
      )}

      {mine && !dropping && (
        <div className="actions">
          {view.offer && (
            <Btn kind="plain" onClick={() => void act({ type: "cancel" })}>
              교환 거두기
            </Btn>
          )}
          {view.phase === "roll" && (
            <Btn onClick={() => void send({ type: "roll" })}>주사위 굴리기</Btn>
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
              카드 사기
              <Goods list={view.costs.card} size={17} />
            </Btn>
          )}
          {main && (
            <Btn kind="plain" onClick={() => setDialog("trade")}>
              바꾸기
            </Btn>
          )}
          {main && <Btn onClick={() => void send({ type: "end" })}>차례 마치기</Btn>}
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
        <Modal title="누구에게서 가져올까요?" onClose={() => setRaid(null)}>
          <div className="actions">
            {victims(raid).map((seat) => (
              <Btn
                key={seat}
                kind="plain"
                onClick={() => void send({ type: "raccoon", land: raid, from: seat })}
              >
                <Avatar seat={seat} /> {players[seat]?.name} (자원 {view.counts[seat]})
              </Btn>
            ))}
          </div>
        </Modal>
      )}
      {dialog === "cards" && (
        <Modal title="내 카드" onClose={() => setDialog(null)}>
          <ul className="island-cards">
            {view.cards.map((card) => (
              <li key={card.kind}>
                <div>
                  <b>
                    {card.name}
                    {card.count > 1 ? ` ×${card.count}` : ""}
                  </b>
                  <small>{about[card.kind]}</small>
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
                    쓰기
                  </Btn>
                )}
              </li>
            ))}
          </ul>
          <small>카드는 산 다음 차례부터, 한 차례에 한 장만 쓸 수 있습니다.</small>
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
        <Modal title="모두에게서 모을 자원" onClose={() => setDialog(null)}>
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

const about: Record<string, string> = {
  guard: "너구리를 옮기고 하나 가져옵니다. 세 번 이상 가장 많이 쓰면 2점.",
  treasure: "가지고만 있어도 1점. 남에게는 보이지 않습니다.",
  roads: "길 두 개를 공짜로 놓습니다.",
  harvest: "은행에서 원하는 자원 두 개를 받습니다.",
  gather: "자원 하나를 골라 모두에게서 전부 모읍니다.",
};

function Harvest(props: { bank: number[]; onPick: (get: number[]) => void; onClose: () => void }) {
  const [get, setGet] = useState(none);
  const list = get.flatMap((n, g) => Array<number>(n).fill(g));
  return (
    <Modal title="받을 자원 두 개" onClose={props.onClose}>
      <Pick value={get} most={list.length >= 2 ? get : props.bank} onChange={setGet} />
      <Btn disabled={list.length !== 2} onClick={() => props.onPick(list)}>
        받기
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
    <Modal title="자원 바꾸기" onClose={props.onClose}>
      <b>내가 줄 것</b>
      <Pick value={give} most={view.hand.map((n, i) => (get[i] ? 0 : n))} onChange={setGive} />
      <b>내가 받을 것</b>
      <Pick value={get} most={give.map((n) => (n ? 0 : 9))} onChange={setGet} />
      <div className="actions">
        <Btn disabled={!ready} onClick={() => void send({ type: "offer", give, get })}>
          모두에게 묻기
        </Btn>
        <Btn
          kind="plain"
          disabled={!bank}
          onClick={() => void send({ type: "bank", give: g, get: t })}
        >
          은행과 바꾸기
        </Btn>
      </div>
      <small>
        은행은 하나를 받으려면 {goods.map((name, i) => `${name} ${view.rates[i]}개`).join(", ")}가
        필요합니다.
      </small>
    </Modal>
  );
}
