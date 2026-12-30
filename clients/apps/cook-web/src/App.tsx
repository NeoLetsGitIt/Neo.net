import { savedValue } from "@neo/app/play";
import { type CSSProperties, lazy, Suspense, useEffect, useRef, useState } from "react";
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

/** 이만큼 가만히 있으면 합칠 수 있는 짝을 흔들어 보여 준다. */
const hintAfter = 6000;
/** 이 안에 이어서 합치면 소리가 한 음씩 높아진다. */
const comboFor = 2500;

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
    const timer = setTimeout(() => setPair(hint(game)), hintAfter);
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
      setToast({ id: next.nextId, title: `레벨 ${level}!`, text: levelNews(level) });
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
    combo.current = { count: now - at < comboFor ? Math.min(count + 1, 7) : 0, at: now };
    sounds.play("merge", 2 ** ((made.level * 2 + combo.current.count * 2) / 12));
    buzz(12);
    if (isMix(made.kind)) {
      // 끌다가 잘못 섞을 수 있어 한 번 되돌릴 수 있게 한다
      setSelected(null);
      setMessage(`${nameOf(made)} 완성!`);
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
      setMessage("자리가 없어요. 합치거나, 요리를 내거나 팔아 보세요.");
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
      return setMessage("이미 가지런해요.");
    }
    change(next, null);
    setFlew(slid(game.cells));
    setMessage("가지런히 정리했어요.");
    setUndo(game);
    buzz(12);
  }

  function clearSelected(at: number, item: Item) {
    if (isDish(item)) fly(cellAt(at), coins.current, coin, 3);
    change(clear(game, at), null);
    setUndo(game);
    const name = nameOf(item);
    setMessage(
      isDish(item) ? `${name}, 코인 ${priceOf(item)}개에 팔았어요.` : `${name}, 버렸어요.`,
    );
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
    setMessage(`맛있게 먹고 갔어요! 코인 ${rewardOf(order)}개를 받았어요.`);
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
        처음부터 다시
      </button>
      <button
        type="button"
        className="quiet"
        onClick={() => {
          book.current?.close();
          account.current?.showModal();
        }}
      >
        내 계정
      </button>
    </>
  );

  return (
    <main style={{ "--rows": rowsOf(game) } as CSSProperties}>
      <header>
        <h1>모락모락 부엌</h1>
        <button
          type="button"
          className="round"
          aria-label={muted ? "소리 켜기" : "소리 끄기"}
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
          aria-label={isWaiting ? "대전, 난입을 기다리는 중" : "대전"}
          onClick={onVersus}
        >
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="m4 4 12 12M20 4 8 16M14 18l4-4M10 18l-4-4M17 17l3 3M7 17l-3 3" />
          </svg>
        </button>
        <button
          type="button"
          className={canBuy(game) ? "round open-shop news" : "round open-shop"}
          aria-label={canBuy(game) ? "가게 늘리기, 살 수 있는 것이 있어요" : "가게 늘리기"}
          onClick={() => shop.current?.showModal()}
        >
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="M4 10v10h16V10M3 9l2-5h14l2 5q-1 3-4.5 0-2.3 3-4.5 0-2.3 3-4.5 0-3.5 3-4.5 0ZM10 20v-5h4v5" />
          </svg>
        </button>
        <button
          type="button"
          className="round open-book"
          aria-label={`요리책 ${count}/${dishes.length}`}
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
                되돌리기
              </button>
            )}
          </div>
        )}
      </section>

      <aside>
        <Book game={game} />
        <div className="line">{more}</div>
      </aside>

      <dialog ref={book} aria-label="요리책" className="sheet">
        <Book game={game} />
        <div className="line foot">
          {more}
          <button type="button" className="serve" onClick={() => book.current?.close()}>
            부엌으로
          </button>
        </div>
      </dialog>

      <dialog ref={shop} aria-label="가게 늘리기">
        <Shop
          game={game}
          onBuy={(next) => {
            change(next, null);
            sounds.play("level");
            buzz(20);
          }}
        />
        <button type="button" className="quiet wide" onClick={() => shop.current?.close()}>
          부엌으로
        </button>
      </dialog>

      <dialog ref={account} aria-label="내 계정">
        <MyAccount />
        <button type="button" className="serve wide" onClick={() => account.current?.close()}>
          부엌으로
        </button>
      </dialog>

      <dialog ref={restart} aria-label="처음부터 다시">
        <h2>처음부터 다시 할까요?</h2>
        <p>판, 요리책, 레벨, 코인이 모두 처음으로 돌아가요. 되돌릴 수 없어요.</p>
        <div className="line">
          <button type="button" className="quiet" onClick={() => restart.current?.close()}>
            아니요
          </button>
          <button
            type="button"
            className="serve"
            onClick={() => {
              restart.current?.close();
              change(newGame(), null);
            }}
          >
            다시 시작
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
  const news = [`코인 ${levelReward(level)}개`];
  if (orderSlots(level) > orderSlots(level - 1)) news.push("손님 자리가 하나 늘었어요");
  if (rowPrices.some((row) => row.level === level)) news.push("판을 한 줄 늘릴 수 있어요");
  return news.join(", ");
}

/** 아무것도 고르지 않았을 때의 한마디. */
function tip(game: Game) {
  if (game.gifts.length > 0) return "선물이 기다려요. 빈 칸이 생기면 놓여요.";
  if (game.orders.some((order) => ready(game, order)))
    return "주문한 요리가 다 됐어요. 손님을 눌러 내 주세요!";
  if (foundDishes(game) === 0) return "도구를 눌러 재료를 꺼내고, 같은 것끼리 끌어다 합쳐 보세요.";
  return "손님을 누르면 만드는 법이 나와요. 서로 다른 재료도 섞여요.";
}

function NewDish({ card, count, onClose }: { card: Card; count: number; onClose(): void }) {
  const box = useRef<HTMLDialogElement>(null);
  useEffect(() => box.current?.showModal(), []);
  const { item, gift } = card;
  const done = count === dishes.length;
  return (
    <dialog ref={box} className="new-dish" aria-label="새 요리" onClose={onClose}>
      <p>{done ? "요리책을 모두 채웠어요!" : `새 요리 완성! ${count}/${dishes.length}`}</p>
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
          <span>{`선물: ${nameOf({ kind: gift, level: 1 })}`}</span>
        </p>
      )}
      <button type="button" className="serve wide" onClick={() => box.current?.close()}>
        {done ? "계속 요리하기" : "좋아요"}
      </button>
    </dialog>
  );
}
