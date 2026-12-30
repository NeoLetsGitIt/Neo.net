import { savedValue, useCellDrag } from "@neo/app/play";
import { type CSSProperties, useEffect, useRef, useState } from "react";
import {
  canMerge,
  chainNames,
  chains,
  clear,
  columns,
  dishes,
  drop,
  firstDish,
  foundDishes,
  type Game,
  hint,
  type Item,
  isDish,
  isTool,
  keyOf,
  nameOf,
  newGame,
  pull,
  readGame,
  tools,
  topLevel,
  topToolLevel,
} from "./game";
import { Scene } from "./Scene";
import { Art } from "./Sprite";
import { sounds } from "./sound";

const saved = savedValue("neo-cook-game", readGame);
/** 이만큼 가만히 있으면 합칠 수 있는 짝을 흔들어 보여 준다. */
const hintAfter = 6000;

type Card = { item: Item; gift?: Item };

export function App() {
  const [game, setGame] = useState<Game>(() => saved.load() ?? newGame());
  const [selected, setSelected] = useState<number | null>(null);
  const [message, setMessage] = useState("");
  /** 방금 치운 것을 되돌릴 판. 다른 것을 하면 사라진다. */
  const [undo, setUndo] = useState<Game | null>(null);
  const [card, setCard] = useState<Card | null>(null);
  const [pair, setPair] = useState<[number, number] | null>(null);
  /** 새로 놓인 것이 어느 칸에서 튀어나왔나, 어느 것이 방금 합쳐졌나 (번호로). */
  const [flew, setFlew] = useState<{ id: number; from: number } | null>(null);
  const [mergedId, setMergedId] = useState(0);
  const [muted, setMuted] = useState(sounds.isMuted);
  const book = useRef<HTMLDialogElement>(null);
  const restart = useRef<HTMLDialogElement>(null);

  useEffect(() => saved.save(game), [game]);
  useEffect(() => {
    setPair(null);
    const timer = setTimeout(() => setPair(hint(game)), hintAfter);
    return () => clearTimeout(timer);
  }, [game]);

  const change = (next: Game, at: number | null) => {
    setGame(next);
    setSelected(at);
    setMessage("");
    setUndo(null);
  };

  const drag = useCellDrag({
    canDrag: (cell) => !!game.cells[cell],
    onDrop(from, to) {
      const { game: next, made, isNewDish, giftAt } = drop(game, from, to);
      change(next, to);
      if (!made) return sounds.play("place");
      setMergedId(made.id);
      if (!isNewDish) return sounds.play("merge");
      sounds.play("dish");
      const gift = giftAt === undefined ? undefined : (next.cells[giftAt] ?? undefined);
      setCard({ item: made, gift });
    },
  });

  function tap(at: number) {
    const item = game.cells[at];
    if (!item) return setSelected(null);
    if (!isTool(item.kind)) {
      // 고른 것과 같은 것을 누르면 끌지 않고도 합친다 (키보드 포함)
      if (selected !== null && canMerge(game.cells[selected], item)) {
        const { game: next, made, isNewDish, giftAt } = drop(game, selected, at);
        change(next, at);
        setMergedId(made?.id ?? 0);
        sounds.play(isNewDish ? "dish" : "merge");
        if (made && isNewDish) {
          setCard({
            item: made,
            gift: giftAt === undefined ? undefined : (next.cells[giftAt] ?? undefined),
          });
        }
        return;
      }
      setMessage("");
      return setSelected(at);
    }
    const out = pull(game, at);
    if (!out) {
      setSelected(at);
      setMessage("자리가 없어요. 합치거나, 요리를 손님상에 내 보세요.");
      return sounds.play("no");
    }
    change(out.game, at);
    setFlew({ id: game.nextId, from: at });
    sounds.play("pull");
  }

  function openBook() {
    book.current?.showModal();
    // 아래 단추에 초점이 가며 밀려 내려간 것을 되돌린다
    book.current?.scrollTo(0, 0);
  }

  function clearSelected(at: number, item: Item) {
    change(clear(game, at), null);
    setUndo(game);
    setMessage(
      isDish(item)
        ? `${nameOf(item.kind, item.level)}, 손님상에 나갔어요!`
        : `${nameOf(item.kind, item.level)}, 버렸어요.`,
    );
    sounds.play(isDish(item) ? "serve" : "place");
  }

  const chosen = selected === null ? null : game.cells[selected];
  const dragged = drag.from === null ? null : game.cells[drag.from];
  const count = foundDishes(game);

  return (
    <main>
      <Scene />
      <header>
        <h1>모락모락 부엌</h1>
        <button
          type="button"
          className="round"
          aria-label={muted ? "소리 켜기" : "소리 끄기"}
          onClick={() => {
            sounds.setMuted(!muted);
            setMuted(!muted);
          }}
        >
          <svg viewBox="0 0 24 24" aria-hidden="true">
            <path d="M4 9v6h4l5 4V5L8 9Z" fill="currentColor" />
            <path d={muted ? "m16 9 6 6m0-6-6 6" : "M16 9q3 3 0 6m3-9q6 6 0 12"} />
          </svg>
        </button>
        <button type="button" className="open-book" onClick={openBook}>
          요리책 <b>{`${count}/${dishes.length}`}</b>
        </button>
      </header>

      <div className="board" onPointerDown={drag.onPointerDown}>
        {game.cells.map((item, at) => {
          const over = drag.over === at;
          const names = ["cell"];
          if (item && isTool(item.kind)) names.push("tool");
          else if (item && isDish(item)) names.push("dish");
          if (selected === at && item) names.push("selected");
          if (over) names.push(canMerge(dragged, item) ? "will-merge" : "over");
          else if (dragged && at !== drag.from && canMerge(dragged, item)) names.push("match");
          if (drag.from === at) names.push("dragging");
          if (pair?.includes(at) && !dragged) names.push("hint");
          const from = flew?.id === item?.id ? flew?.from : undefined;
          const fly =
            from === undefined
              ? undefined
              : ({
                  "--x": (from % columns) - (at % columns),
                  "--y": Math.floor(from / columns) - Math.floor(at / columns),
                } as CSSProperties);
          return (
            <button
              // biome-ignore lint/suspicious/noArrayIndexKey: 칸은 자리가 곧 이름이다
              key={at}
              type="button"
              className={names.join(" ")}
              data-cell={at}
              aria-label={item ? label(item) : "빈 칸"}
              onClick={() => tap(at)}
            >
              {item && (
                <span key={item.id} data-drag>
                  <span
                    className={fly ? "item fly" : item.id === mergedId ? "item merged" : "item"}
                    style={fly}
                  >
                    <Art kind={item.kind} level={item.level} />
                  </span>
                </span>
              )}
            </button>
          );
        })}
      </div>

      <section className="info" aria-live="polite">
        {chosen && selected !== null ? (
          <>
            <div className="line">
              <h2>{nameOf(chosen.kind, chosen.level)}</h2>
              {!isTool(chosen.kind) && (
                <button
                  type="button"
                  className={isDish(chosen) ? "serve" : "quiet"}
                  onClick={() => clearSelected(selected, chosen)}
                >
                  {isDish(chosen) ? "손님상에 내기" : "버리기"}
                </button>
              )}
            </div>
            {isTool(chosen.kind) ? (
              <p>
                {message ||
                  (chosen.level < topToolLevel
                    ? `눌러서 재료를 꺼내요. 같은 ${tools[chosen.kind].name}끼리 합치면 더 좋은 재료도 나와요.`
                    : "눌러서 재료를 꺼내요. 가장 좋은 도구예요!")}
              </p>
            ) : (
              <Steps kind={chosen.kind} found={game.found} at={chosen.level} />
            )}
          </>
        ) : (
          <div className="line">
            <p>{message || "도구를 눌러 재료를 꺼내고, 같은 것끼리 끌어다 합쳐 보세요."}</p>
            {undo && (
              <button type="button" className="quiet" onClick={() => change(undo, null)}>
                되돌리기
              </button>
            )}
          </div>
        )}
      </section>

      <aside>
        <Book game={game} />
        <button type="button" className="quiet" onClick={() => restart.current?.showModal()}>
          처음부터 다시
        </button>
      </aside>

      <dialog ref={book} aria-label="요리책" className="sheet">
        <Book game={game} />
        <div className="line">
          <button
            type="button"
            className="quiet"
            onClick={() => {
              book.current?.close();
              restart.current?.showModal();
            }}
          >
            처음부터 다시
          </button>
          <button type="button" className="serve" onClick={() => book.current?.close()}>
            부엌으로
          </button>
        </div>
      </dialog>

      <dialog ref={restart} aria-label="처음부터 다시">
        <h2>처음부터 다시 할까요?</h2>
        <p>판과 요리책이 모두 비워져요. 되돌릴 수 없어요.</p>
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

      {card && <NewDish card={card} count={count} onClose={() => setCard(null)} />}
    </main>
  );
}

const label = (item: Item) =>
  isTool(item.kind)
    ? `${nameOf(item.kind, item.level)} ${item.level}단계, 눌러서 재료 꺼내기`
    : nameOf(item.kind, item.level);

/** 한 갈래의 여섯 단계. 아직 못 만든 것은 그림자. */
function Steps({ kind, found, at }: { kind: keyof typeof chains; found: string[]; at: number }) {
  return (
    <ol className="steps">
      {chains[kind].map((name, i) => {
        const known = found.includes(keyOf(kind, i + 1));
        return (
          <li key={name} className={i + 1 === at ? "now" : undefined}>
            <Art kind={kind} level={i + 1} hidden={!known} />
            <span className="sr">{known ? name : "아직 모름"}</span>
          </li>
        );
      })}
    </ol>
  );
}

function Book({ game }: { game: Game }) {
  const count = foundDishes(game);
  return (
    <div className="book">
      <h2>{`요리책 ${count}/${dishes.length}`}</h2>
      <ul>
        {chainNames.flatMap((kind) =>
          chains[kind].slice(firstDish - 1, topLevel).map((name, i) => {
            const level = firstDish + i;
            const known = game.found.includes(keyOf(kind, level));
            const times = game.served[keyOf(kind, level)] ?? 0;
            return (
              <li key={name} className={known ? "known" : undefined}>
                <Art kind={kind} level={level} hidden={!known} />
                <span>{known ? name : "?"}</span>
                {times > 0 && <small>{`${times}번 냄`}</small>}
              </li>
            );
          }),
        )}
      </ul>
    </div>
  );
}

function NewDish({ card, count, onClose }: { card: Card; count: number; onClose(): void }) {
  const box = useRef<HTMLDialogElement>(null);
  useEffect(() => box.current?.showModal(), []);
  const { item, gift } = card;
  const done = count === dishes.length;
  return (
    <dialog ref={box} className="new-dish" aria-label="새 요리" onClose={onClose}>
      <p>{done ? "요리책을 모두 채웠어요!" : "새 요리 완성!"}</p>
      <div className="big">
        <Art kind={item.kind} level={item.level} />
      </div>
      <h2>{nameOf(item.kind, item.level)}</h2>
      {gift && (
        <p className="gift">
          <Art kind={gift.kind} level={gift.level} />
          <span>{`선물: ${nameOf(gift.kind, gift.level)}`}</span>
        </p>
      )}
      <button type="button" className="serve" onClick={() => box.current?.close()}>
        {done ? "계속 요리하기" : "좋아요"}
      </button>
    </dialog>
  );
}
