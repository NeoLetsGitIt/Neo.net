import { savedValue } from "@neo/app/play";
import { type CSSProperties, lazy, Suspense, useEffect, useRef, useState } from "react";
import app from "../app.json";
import { screen } from "../rules.json";
import { currentGame, keepGame, setMuted as keepMuted, useAccount, useSaving } from "./account";
import { Board, type Flight, popped, SortButton, slid } from "./Board";
import { Book } from "./Book";
import {
  arrange,
  canMerge,
  clear,
  dishes,
  drop,
  foundDishes,
  fulfil,
  type Game,
  hint,
  type Item,
  isDish,
  isMix,
  isTool,
  layoutOf,
  levelOf,
  levelReward,
  nameOf,
  newDishCoins,
  newGame,
  orderSlots,
  priceOf,
  pull,
  ready,
  rewardOf,
  rowPrices,
  rowsOf,
  settle,
  skip,
  sorted,
  type Tool,
} from "./game";
import { ItemInfo, OrderInfo } from "./Info";
import { buzz, coin, fly } from "./juice";
import { Choice, Login, MyAccount, Unsaved } from "./Login";
import { Orders } from "./Orders";
import { Scene } from "./Scene";
import { canBuy, Shop } from "./Shop";
import { Art } from "./Sprite";
import { Coins, Status } from "./Status";
import { sounds } from "./sound";
import { t } from "./text";

type Card = { item: Item; gift?: Tool };

/** 대전은 하는 사람만 받는다. */
const Versus = lazy(() => import("./versus/Versus"));
/** 난입을 받거나 겨루던 중이면 이름이 남아 있다 — 새로 고쳐도 잇는다. */
const inVersus = savedValue("neo-cook-versus", (raw) => (raw === true ? true : null));

export function App() {
  const { phase } = useAccount();
  return (
    <>
      <Scene />
      {phase === "in" ? <Inside /> : <Login />}
    </>
  );
}

function Inside() {
  const { round } = useAccount();
  const conflict = useSaving()?.conflict;
  const [asked, setAsked] = useState(() => inVersus.load() ?? false);
  const [open, setOpen] = useState(false);
  /** 겨루는 동안 혼자 하던 부엌은 그대로 멈춰 둔다. */
  const [status, setStatus] = useState<"alone" | "waiting" | "playing">("alone");
  return (
    <>
      {status !== "playing" && conflict && <Choice {...conflict} />}
      {status !== "playing" && !conflict && (
        <Kitchen
          key={round}
          isWaiting={status === "waiting"}
          onVersus={() => {
            setAsked(true);
            setOpen(true);
          }}
        />
      )}
      {asked && (
        <Suspense fallback={null}>
          <Versus
            open={open}
            onClose={() => setOpen(false)}
            onStatus={(next) => {
              setStatus(next);
              if (next === "alone") inVersus.clear();
              else inVersus.save(true);
            }}
          />
        </Suspense>
      )}
    </>
  );
}

function Kitchen({ isWaiting, onVersus }: { isWaiting: boolean; onVersus(): void }) {
  const [game, setGame] = useState<Game>(currentGame);
  useEffect(() => keepGame(game), [game]);
  const [selected, setSelected] = useState<number | null>(null);
  const [orderId, setOrderId] = useState<number | null>(null);
  const [message, setMessage] = useState("");
  /** 방금 치우거나 섞은 것을 되돌릴 판. 다른 것을 하면 사라진다. */
  const [undo, setUndo] = useState<Game | null>(null);
  const [card, setCard] = useState<Card | null>(null);
  const [pair, setPair] = useState<[number, number] | null>(null);
  const [toast, setToast] = useState<{ id: number; title: string; text: string } | null>(null);
  /** 새로 놓인 것들이 어느 칸에서 튀어나왔나, 어느 것이 방금 합쳐졌나 (번호로). */
  const [flew, setFlew] = useState<Flight | null>(null);
  const [mergedId, setMergedId] = useState(0);
  const [muted, setMuted] = useState(sounds.isMuted);
  const combo = useRef({ count: 0, at: 0 });
  const coins = useRef<HTMLSpanElement>(null);
  const board = useRef<HTMLDivElement>(null);
  const book = useRef<HTMLDialogElement>(null);
  const shop = useRef<HTMLDialogElement>(null);
  const restart = useRef<HTMLDialogElement>(null);
  const account = useRef<HTMLDialogElement>(null);

  useEffect(() => {
    setPair(null);
    const timer = setTimeout(() => setPair(hint(game)), screen.hintAfterSeconds * 1000);
    return () => clearTimeout(timer);
  }, [game]);

  // 새 요리 창에 가리지 않게, 창을 닫은 뒤에 알린다
  const news = card ? null : toast;
  useEffect(() => {
    if (!news) return;
    sounds.play("level");
    buzz([20, 40, 40]);
  }, [news]);

  const readyCount = game.orders.filter((o) => ready(game, o)).length;
  const wasReady = useRef(readyCount);
  useEffect(() => {
    if (readyCount > wasReady.current) sounds.play("ready");
    wasReady.current = readyCount;
  }, [readyCount]);

  function change(next: Game, at: number | null) {
    setGame(settle(next));
    setSelected(at);
    setOrderId(null);
    setMessage("");
    setUndo(null);
    setFlew(null);
    const { level } = levelOf(next.xp);
    if (level > levelOf(game.xp).level) {
      setToast({ id: next.nextId, title: t("level.title", level), text: levelNews(level) });
    }
  }

  /** 합치거나 섞거나 자리를 바꾼다. */
  function put(from: number, to: number) {
    const { game: next, made, isNewDish, gift } = drop(game, from, to);
    change(next, to);
    if (!made) return sounds.play("place");
    setMergedId(made.id);
    if (isNewDish) {
      sounds.play("dish");
      buzz([15, 30, 30]);
      return setCard({ item: made, gift });
    }
    const now = Date.now();
    const { count, at } = combo.current;
    const isCombo = now - at < screen.comboSeconds * 1000;
    combo.current = { count: isCombo ? Math.min(count + 1, screen.comboMax) : 0, at: now };
    sounds.play("merge", 2 ** ((made.level * 2 + combo.current.count * 2) / 12));
    buzz(12);
    if (isMix(made.kind)) {
      // 끌다가 잘못 섞을 수 있어 한 번 되돌릴 수 있게 한다
      setSelected(null);
      setMessage(t("board.mixed", nameOf(made)));
      setUndo(game);
    }
  }

  function tap(at: number) {
    const item = game.cells[at];
    setOrderId(null);
    if (!item) return setSelected(null);
    if (!isTool(item.kind)) {
      // 고른 것과 같은 것을 누르면 끌지 않고도 합친다 (키보드 포함)
      if (selected !== null && canMerge(game.cells[selected], item)) return put(selected, at);
      setMessage("");
      return setSelected(at);
    }
    const out = pull(game, at);
    if (!out) {
      setSelected(at);
      setMessage(t("board.full"));
      buzz([10, 40, 10]);
      return sounds.play("no");
    }
    change(out.game, at);
    setFlew(
      popped(
        out.to.map((_, i) => game.nextId + i),
        at,
      ),
    );
    sounds.play(out.to.length > 1 ? "double" : "pull");
  }

  /** 가지런히 놓는다. 합치지는 않는다. */
  function sort() {
    const next = arrange(game, sorted(game));
    const isSame = layoutOf(next).join() === layoutOf(game).join();
    sounds.play("place");
    if (isSame) {
      setSelected(null);
      setOrderId(null);
      return setMessage(t("board.already_sorted"));
    }
    change(next, null);
    setFlew(slid(game.cells));
    setMessage(t("board.sorted"));
    setUndo(game);
    buzz(12);
  }

  function clearSelected(at: number, item: Item) {
    if (isDish(item)) fly(cellAt(at), coins.current, coin, 3);
    change(clear(game, at), null);
    setUndo(game);
    const name = nameOf(item);
    setMessage(isDish(item) ? t("board.sold", name, priceOf(item)) : t("board.thrown", name));
    sounds.play(isDish(item) ? "coins" : "place");
  }

  function serveOrder(id: number, element: Element) {
    const order = game.orders.find((o) => o.id === id);
    if (!order) return;
    for (const at of ready(game, order) ?? []) {
      const picture = cellAt(at)?.querySelector("img");
      if (picture) fly(cellAt(at), element, () => picture.cloneNode() as HTMLElement);
    }
    fly(element, coins.current, coin, 6);
    change(fulfil(game, id), null);
    setMessage(t("board.served", rewardOf(order)));
    sounds.play("serve");
    buzz([15, 30, 15]);
  }
  function takeBack() {
    if (!undo) return;
    change(undo, null);
    setFlew(slid(game.cells));
  }
  const cellAt = (at: number) => board.current?.querySelector(`[data-cell="${at}"]`) ?? null;

  function openBook() {
    book.current?.showModal();
    // 아래 단추에 초점이 가며 밀려 내려간 것을 되돌린다
    book.current?.scrollTo(0, 0);
  }

  const chosen = selected === null ? null : game.cells[selected];
  const order = game.orders.find((o) => o.id === orderId);
  const count = foundDishes(game);
  const askRestart = () => {
    book.current?.close();
    restart.current?.showModal();
  };
  const more = (
    <>
      <button type="button" className="quiet" onClick={askRestart}>
        {t("restart.title")}
      </button>
      <button
        type="button"
        className="quiet"
        onClick={() => {
          book.current?.close();
          account.current?.showModal();
        }}
      >
        {t("account.title")}
      </button>
    </>
  );

  return (
    <main style={{ "--rows": rowsOf(game) } as CSSProperties}>
      <header>
        <h1>{app.name}</h1>
        <button
          type="button"
          className="round"
          aria-label={t(muted ? "top.sound_on" : "top.sound_off")}
          onClick={() => {
            keepMuted(!muted);
            setMuted(!muted);
          }}
        >
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="M4 9v6h4l5 4V5L8 9Z" fill="currentColor" />
            <path d={muted ? "m16 9 6 6m0-6-6 6" : "M16 9q3 3 0 6m3-9q6 6 0 12"} />
          </svg>
        </button>
        <button
          type="button"
          className={isWaiting ? "round open-versus news" : "round open-versus"}
          aria-label={t(isWaiting ? "top.versus_waiting" : "top.versus")}
          onClick={onVersus}
        >
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="m4 4 12 12M20 4 8 16M14 18l4-4M10 18l-4-4M17 17l3 3M7 17l-3 3" />
          </svg>
        </button>
        <button
          type="button"
          className={canBuy(game) ? "round open-shop news" : "round open-shop"}
          aria-label={t(canBuy(game) ? "top.shop_can_buy" : "top.shop")}
          onClick={() => shop.current?.showModal()}
        >
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="M4 10v10h16V10M3 9l2-5h14l2 5q-1 3-4.5 0-2.3 3-4.5 0-2.3 3-4.5 0-3.5 3-4.5 0ZM10 20v-5h4v5" />
          </svg>
        </button>
        <button
          type="button"
          className="round open-book"
          aria-label={t("book.title", count, dishes.length)}
          onClick={openBook}
        >
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="M12 6q-4-3-9-2v14q5-1 9 2 4-3 9-2V4q-5-1-9 2Zm0 0v14" />
          </svg>
        </button>
      </header>
      <Status game={game} coins={coins}>
        <SortButton onClick={sort} />
      </Status>
      <Orders
        game={game}
        selected={orderId}
        onPick={(id) => {
          setSelected(null);
          setUndo(null);
          setOrderId(id === orderId ? null : id);
        }}
        onServe={serveOrder}
      />

      <Board
        ref={board}
        cells={game.cells}
        selected={selected}
        pair={pair}
        flew={flew}
        mergedId={mergedId}
        onDrop={put}
        onTap={tap}
      />

      <section className="info" aria-live="polite">
        {order ? (
          <OrderInfo
            game={game}
            order={order}
            onMix={put}
            onSkip={() => {
              change(skip(game, order.id), null);
              sounds.play("place");
            }}
          />
        ) : chosen && selected !== null ? (
          <ItemInfo
            game={game}
            item={chosen}
            message={message}
            onMix={put}
            onClear={() => clearSelected(selected, chosen)}
          />
        ) : (
          <div className="line">
            <p>{message || tip(game)}</p>
            {undo && (
              <button type="button" className="quiet" onClick={takeBack}>
                {t("common.undo")}
              </button>
            )}
          </div>
        )}
      </section>

      <aside>
        <Book game={game} />
        <div className="line">{more}</div>
      </aside>

      <dialog ref={book} aria-label={t("top.book")} className="sheet">
        <Book game={game} />
        <div className="line foot">
          {more}
          <button type="button" className="serve" onClick={() => book.current?.close()}>
            {t("common.to_kitchen")}
          </button>
        </div>
      </dialog>

      <dialog ref={shop} aria-label={t("top.shop")}>
        <Shop
          game={game}
          onBuy={(next) => {
            change(next, null);
            sounds.play("level");
            buzz(20);
          }}
        />
        <button type="button" className="quiet wide" onClick={() => shop.current?.close()}>
          {t("common.to_kitchen")}
        </button>
      </dialog>

      <dialog ref={account} aria-label={t("account.title")}>
        <MyAccount />
        <button type="button" className="serve wide" onClick={() => account.current?.close()}>
          {t("common.to_kitchen")}
        </button>
      </dialog>

      <dialog ref={restart} aria-label={t("restart.title")}>
        <h2>{t("restart.ask")}</h2>
        <p>{t("restart.warning")}</p>
        <div className="line">
          <button type="button" className="quiet" onClick={() => restart.current?.close()}>
            {t("restart.no")}
          </button>
          <button
            type="button"
            className="serve"
            onClick={() => {
              restart.current?.close();
              change(newGame(), null);
            }}
          >
            {t("restart.yes")}
          </button>
        </div>
      </dialog>

      <Unsaved />
      {news && (
        <div key={news.id} className="toast" role="status">
          <b>{news.title}</b>
          <span>{news.text}</span>
        </div>
      )}
      {card && <NewDish card={card} count={count} onClose={() => setCard(null)} />}
    </main>
  );
}

function levelNews(level: number) {
  const news = [t("common.coins", levelReward(level))];
  if (orderSlots(level) > orderSlots(level - 1)) news.push(t("level.more_guests"));
  if (rowPrices.some((row) => row.level === level)) news.push(t("level.more_rows"));
  return news.join(", ");
}

/** 아무것도 고르지 않았을 때의 한마디. */
function tip(game: Game) {
  if (game.gifts.length > 0) return t("tip.gift");
  if (game.orders.some((order) => ready(game, order))) return t("tip.ready");
  if (foundDishes(game) === 0) return t("tip.first");
  return t("tip.usual");
}

function NewDish({ card, count, onClose }: { card: Card; count: number; onClose(): void }) {
  const box = useRef<HTMLDialogElement>(null);
  useEffect(() => box.current?.showModal(), []);
  const { item, gift } = card;
  const done = count === dishes.length;
  return (
    <dialog ref={box} className="new-dish" aria-label={t("new.title")} onClose={onClose}>
      <p>{done ? t("new.all_done") : t("new.done", count, dishes.length)}</p>
      <div className="big">
        <Art food={item} moving />
      </div>
      <h2>{nameOf(item)}</h2>
      <p className="gift">
        <Coins count={newDishCoins} />
      </p>
      {gift && (
        <p className="gift">
          <Art food={{ kind: gift, level: 1 }} />
          <span>{t("new.gift", nameOf({ kind: gift, level: 1 }))}</span>
        </p>
      )}
      <button type="button" className="serve wide" onClick={() => box.current?.close()}>
        {t(done ? "new.close_all_done" : "new.close")}
      </button>
    </dialog>
  );
}
