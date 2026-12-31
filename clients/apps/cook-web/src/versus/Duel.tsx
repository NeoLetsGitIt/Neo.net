import { type CSSProperties, type ReactNode, useEffect, useRef, useState } from "react";
import { duel } from "../../rules.json";
import { Board, type Flight, popped, SortButton, slid } from "../Board";
import {
  arrange,
  canMerge,
  clear,
  drop,
  foodOf,
  type Game,
  type Item,
  isTool,
  layoutOf,
  mixFor,
  nameOf,
  ready,
  sorted,
  startRows,
} from "../game";
import { ItemInfo, OrderInfo } from "../Info";
import { buzz, fly } from "../juice";
import { Orders } from "../Orders";
import { Picture } from "../Sprite";
import { sounds } from "../sound";
import { t } from "../text";
import { act, again, leave, notify, type Room, serverNow, useVersus } from "./session";
import { clock, type DuelView, madeId, type Pending, predict } from "./view";

/** 서버 시각. `every` 밀리초마다 다시 그린다. */
function useNow(every: number) {
  const [now, setNow] = useState(serverNow);
  useEffect(() => {
    const timer = setInterval(() => setNow(serverNow()), every);
    return () => clearInterval(timer);
  }, [every]);
  return now;
}

/** 한 판. 새 판마다 새로 만든다. */
export function Duel({ room, play }: { room: Room; play: NonNullable<Room["play"]> }) {
  const { view, result } = play;
  const { online } = useVersus();
  const me = room.you;
  const other = 1 - me;
  const [pending, setPending] = useState<Pending[]>([]);
  const lastN = useRef(view.acked);
  const [selected, setSelected] = useState<number | null>(null);
  const [orderId, setOrderId] = useState<number | null>(null);
  const [mergedId, setMergedId] = useState(0);
  const board = useRef<HTMLDivElement>(null);
  const giveUp = useRef<HTMLDialogElement>(null);
  const isOn = useNow(200) >= view.startsAt && !result;
  const game = predict(view, pending);

  // 도구에서 막 나온 재료는 도구에서 튀어나온다
  const seen = useRef(new Set(view.cells.map((c) => c?.id)));
  const [flew, setFlew] = useState<Flight | null>(null);
  useEffect(() => {
    const ids = view.cells.flatMap((c) => (c && c.id > 0 && !seen.current.has(c.id) ? [c.id] : []));
    for (const id of ids) seen.current.add(id);
    const pulled = ids.filter((id) => id < madeId);
    if (pulled.length > 0) setFlew(popped(pulled, view.lastPull));
    setPending((all) =>
      all.some((p) => p.n <= view.acked) ? all.filter((p) => p.n > view.acked) : all,
    );
  }, [view]);

  // 누가 주문을 냈다
  const [news, setNews] = useState<{ id: number; mine: boolean; dish: string } | null>(null);
  const served = useRef(view.lastOrder?.id);
  useEffect(() => {
    const { lastOrder, lastSeat } = view;
    if (!lastOrder || served.current === lastOrder.id) return;
    served.current = lastOrder.id;
    const mine = lastSeat === me;
    setNews({ id: lastOrder.id, mine, dish: nameOf(foodOf(lastOrder.wants[0] ?? "")) });
    sounds.play(mine ? "serve" : "no");
    buzz(mine ? [15, 30, 15] : [10, 40, 10]);
  }, [view, me]);

  /** 정리하기 전의 자리. 다른 것을 하면 사라진다. */
  const [unsorted, setUnsorted] = useState<number[] | null>(null);

  /** 서버에 보내고, 미리 알 수 있는 것은 먼저 그린다. */
  function send(action: Record<string, unknown>, apply?: Pending["apply"]) {
    const n = ++lastN.current;
    if (apply) setPending((all) => [...all, { n, apply }]);
    setUnsorted(null);
    setFlew(null);
    void act({ ...action, n }).then((error) => {
      if (!error) return;
      setPending((all) => all.filter((p) => p.n !== n));
      notify(error);
    });
  }

  function put(from: number, to: number) {
    const item = game.cells[from];
    if (!isOn || !item || from === to) return;
    const onto = game.cells[to] ?? null;
    const apply = (now: Game) =>
      now.cells[from]?.id === item.id && (now.cells[to]?.id ?? 0) === (onto?.id ?? 0)
        ? drop(now, from, to).game
        : now;
    const { made } = drop(game, from, to);
    send({ type: "drop", from, to, item: item.id, onto: onto?.id ?? 0 }, apply);
    setOrderId(null);
    setSelected(made && mixFor(item, onto) ? null : to);
    if (!made) return sounds.play("place");
    setMergedId(made.id);
    sounds.play("merge", 2 ** ((made.level * 2) / 12));
    buzz(12);
  }

  function tap(at: number) {
    const item = game.cells[at];
    if (!isOn) return;
    setOrderId(null);
    if (!item) return setSelected(null);
    if (!isTool(item.kind)) {
      if (selected !== null && canMerge(game.cells[selected], item)) return put(selected, at);
      return setSelected(at);
    }
    setSelected(null);
    if (game.cells.every(Boolean)) {
      notify(t("duel.full"));
      return sounds.play("no");
    }
    send({ type: "pull", at });
    sounds.play("pull");
  }

  /** 가지런히 놓는다. 방금 정리했으면 되돌린다. */
  function sort() {
    if (!isOn) return;
    const layout = unsorted ?? sorted(game);
    const before = layoutOf(game);
    sounds.play("place");
    if (layout.join() === before.join()) return;
    send({ type: "arrange", layout }, (now) => arrange(now, layout));
    setFlew(slid(game.cells));
    setUnsorted(unsorted ? null : before);
    setSelected(null);
  }

  function throwAway(at: number, item: Item) {
    send({ type: "clear", at, item: item.id }, (now) =>
      now.cells[at]?.id === item.id ? clear(now, at) : now,
    );
    setSelected(null);
    sounds.play("place");
  }

  function serve(id: number, card: Element) {
    const order = game.orders.find((o) => o.id === id);
    if (!isOn || !order) return;
    for (const at of ready(game, order) ?? []) {
      const cell = board.current?.querySelector(`[data-cell="${at}"]`) ?? null;
      const picture = cell?.querySelector("img");
      if (picture) fly(cell, card, () => picture.cloneNode() as HTMLElement);
    }
    send({ type: "serve", order: id });
    setSelected(null);
  }

  const chosen = selected === null ? null : game.cells[selected];
  // 아무것도 고르지 않았으면 첫 주문의 만드는 법을 보여 준다
  const order = game.orders.find((o) => o.id === orderId) ?? game.orders[0];

  return (
    <main className="duel" style={{ "--rows": startRows } as CSSProperties}>
      <header className="scores">
        <Score name={room.players[me]?.name} count={view.scores[me] ?? 0} goal={view.goal} />
        <Clock deadline={play.deadline} startsAt={view.startsAt} />
        <Score
          name={room.players[other]?.name}
          count={view.scores[other] ?? 0}
          goal={view.goal}
          isRival
        />
      </header>
      <div className="line trouble" role="status">
        <Trouble
          online={online}
          isGone={!room.players[other]?.connected}
          loseAt={view.loseAt[other] ?? 0}
        >
          {news ? (
            <p key={news.id} className={news.mine ? "news" : "news lost"}>
              {t(news.mine ? "duel.i_served" : "duel.rival_served", news.dish)}
            </p>
          ) : (
            <p className="tip">{t("duel.tip")}</p>
          )}
        </Trouble>
        <SortButton undo={!!unsorted} onClick={sort} />
        <button type="button" className="quiet" onClick={() => giveUp.current?.showModal()}>
          {t("duel.quit")}
        </button>
      </div>
      <div className="table">
        <Orders
          game={game}
          selected={chosen ? null : (order?.id ?? null)}
          onPick={(id) => {
            setSelected(null);
            setOrderId(id);
          }}
          onServe={serve}
          prize={t("duel.point")}
        />
        <RivalBoard cells={view.rival} name={room.players[other]?.name ?? t("duel.rival")} />
      </div>

      <Board
        ref={board}
        cells={game.cells}
        selected={selected}
        flew={flew}
        mergedId={mergedId}
        onDrop={put}
        onTap={tap}
      />

      <section className="info">
        {chosen && selected !== null ? (
          <ItemInfo
            game={game}
            item={chosen}
            message=""
            onMix={put}
            onClear={() => throwAway(selected, chosen)}
            noCoins
          />
        ) : (
          order && <OrderInfo game={game} order={order} onMix={put} />
        )}
      </section>

      {!result && <Countdown startsAt={view.startsAt} room={room} />}
      {result && <Result room={room} view={view} winners={result.winners} />}

      <dialog ref={giveUp} aria-label={t("duel.quit")}>
        <h2>{t("duel.quit_ask")}</h2>
        <p>{t("duel.quit_warning")}</p>
        <div className="line">
          <button type="button" className="quiet" onClick={() => giveUp.current?.close()}>
            {t("duel.quit_no")}
          </button>
          <button type="button" className="serve" onClick={() => void leave()}>
            {t("duel.quit_yes")}
          </button>
        </div>
      </dialog>
    </main>
  );
}

function Score(props: { name?: string; count: number; goal: number; isRival?: boolean }) {
  const { name, count, goal, isRival } = props;
  return (
    <div className={isRival ? "score rival" : "score"}>
      <b>{name}</b>
      <span className="pips" role="img" aria-label={t("duel.score", count)}>
        {Array.from({ length: goal }, (_, i) => (
          // biome-ignore lint/suspicious/noArrayIndexKey: 점수 칸은 차례가 곧 이름이다
          <i key={i} className={i < count ? "on" : undefined} />
        ))}
      </span>
    </div>
  );
}

function Clock({ deadline, startsAt }: { deadline: number | null; startsAt: number }) {
  const now = useNow(500);
  const left = (deadline ?? now) - Math.max(now, startsAt);
  return (
    <time className={left < duel.hurrySeconds * 1000 ? "hurry" : undefined}>{clock(left)}</time>
  );
}

function Trouble(props: {
  online: boolean;
  isGone: boolean;
  loseAt: number;
  /** 아무 일 없을 때. */
  children: ReactNode;
}) {
  const now = useNow(500);
  if (!props.online) return <p>{t("duel.offline")}</p>;
  if (!props.isGone) return props.children;
  return (
    <p>
      {t("duel.rival_offline")}{" "}
      {props.loseAt > 0
        ? t("duel.rival_wait", Math.max(0, Math.ceil((props.loseAt - now) / 1000)))
        : t("duel.rival_wait_short")}
    </p>
  );
}

/** 상대의 판을 작게. 무엇을 만들고 있는지 엿볼 수 있다. */
const RivalBoard = ({ cells, name }: { cells: string[]; name: string }) => (
  <div
    className="rival-board"
    role="img"
    aria-label={t("duel.rival_board", name, cells.filter(Boolean).length)}
  >
    {cells.map((key, at) => (
      // biome-ignore lint/suspicious/noArrayIndexKey: 칸은 자리가 곧 이름이다
      <span key={at}>{key && <Picture name={key} />}</span>
    ))}
  </div>
);

function Countdown({ startsAt, room }: { startsAt: number; room: Room }) {
  const left = Math.ceil((startsAt - useNow(100)) / 1000);
  useEffect(() => {
    if (left > 3 || left < 0) return;
    sounds.play(left > 0 ? "place" : "level");
    buzz(left > 0 ? 15 : 40);
  }, [left]);
  if (left <= 0) return null;
  const [host, guest] = room.players;
  return (
    <div className="countdown" role="alert">
      <h2>{t(room.you === 0 ? "duel.start_host" : "duel.start_guest")}</h2>
      <p>
        <b>{host?.name}</b> {t("duel.against")} <b>{guest?.name}</b>
      </p>
      <strong key={left}>{left > 3 ? t("duel.get_ready") : left}</strong>
      <p>{t("duel.how", duel.goal)}</p>
    </div>
  );
}

function Result({ room, view, winners }: { room: Room; view: DuelView; winners: number[] }) {
  const box = useRef<HTMLDialogElement>(null);
  const me = room.you;
  const rival = room.players[1 - me];
  const isDraw = winners.length > 1;
  const isWon = !isDraw && winners.includes(me);
  useEffect(() => {
    box.current?.showModal();
    sounds.play(isWon ? "dish" : "ready");
    buzz(isWon ? [20, 40, 40] : 30);
  }, [isWon]);
  const wants = room.players[me]?.again;
  const { ending } = view;
  return (
    <dialog
      ref={box}
      className="new-dish result"
      aria-label={t("duel.result")}
      onCancel={(e) => e.preventDefault()}
    >
      <h2>{t(isDraw ? "duel.draw" : isWon ? "duel.won" : "duel.lost")}</h2>
      <p>{ending && ending !== "goal" && t(`duel.ending_${ending}`)}</p>
      <div className="final">
        <span>{room.players[me]?.name}</span>
        <b>{`${view.scores[me]} : ${view.scores[1 - me]}`}</b>
        <span>{rival?.name}</span>
      </div>
      <p role="status">
        {rival?.left
          ? t("duel.rival_left")
          : rival?.again
            ? t("duel.rival_again")
            : wants
              ? t("duel.waiting_answer")
              : ""}
      </p>
      {!rival?.left && (
        <button type="button" className="serve wide" disabled={wants} onClick={() => void again()}>
          {t("duel.again")}
        </button>
      )}
      <button type="button" className="quiet wide" onClick={() => void leave()}>
        {t("duel.my_kitchen")}
      </button>
    </dialog>
  );
}
