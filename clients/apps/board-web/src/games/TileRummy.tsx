import { useMemo, useState } from "react";
import type { GameProps } from "../types";
import { Art, Avatar, Btn } from "../ui";
import { arrange, isJoker, sortHand, tileColor, tileNumber } from "./rummy";

interface View {
  /** 첫 등록에 필요한 합. */
  firstMeld: number;
  table: number[][];
  hand: number[];
  counts: number[];
  opened: boolean[];
  pool: number;
  turn: number;
  fresh: number[];
  hands: number[][] | null;
}

const inks = ["#e8344e", "#2f72dc", "#4a3350", "#e07b00"];

export function TileRummy(props: GameProps<View>) {
  // 바닥 · 손패 · 차례가 바뀌면 옮기던 것을 버리고 새로 시작한다 (접속 알림 같은 다른 변화에는 그대로)
  const { table, hand, turn } = props.view;
  return <Board key={JSON.stringify([table, hand, turn])} {...props} />;
}

function Board({ view, you, players, act, over }: GameProps<View>) {
  const [sets, setSets] = useState<number[][]>(view.table);
  const [picked, setPicked] = useState<number[]>([]);
  const [sort, setSort] = useState<"color" | "number">("color");
  const mine = view.turn === you && !over;
  const placed = useMemo(() => new Set(sets.flat()), [sets]);
  const original = useMemo(() => new Set(view.table.flat()), [view.table]);
  const hand = sortHand(
    view.hand.filter((t) => !placed.has(t)),
    sort,
  );
  const added = view.hand.length - hand.length;
  const valid = sets.every((s) => arrange(s));
  const opening = sets
    .filter((s) => s.every((t) => !original.has(t)))
    .reduce((sum, s) => sum + (arrange(s)?.value ?? 0), 0);

  const toggle = (t: number) =>
    mine && setPicked((p) => (p.includes(t) ? p.filter((x) => x !== t) : [...p, t]));

  /** 고른 타일을 세트로 (index 가 없으면 새 세트, -1 이면 내 패로). */
  const move = (index?: number) => {
    const moving = index === -1 ? picked.filter((t) => !original.has(t)) : picked;
    if (!moving.length) return;
    const next = sets.map((s) => s.filter((t) => !moving.includes(t)));
    if (index === undefined) next.push(moving);
    else if (index >= 0) next[index] = [...(next[index] ?? []), ...moving];
    setSets(next.filter((s) => s.length).map((s) => arrange(s)?.tiles ?? sortHand(s, "color")));
    setPicked([]);
  };

  const tile = (t: number) => (
    <button
      type="button"
      key={t}
      className={`num-tile ${picked.includes(t) ? "picked" : ""} ${view.fresh.includes(t) ? "fresh" : ""} ${placed.has(t) && !original.has(t) ? "added" : ""}`}
      style={{ color: inks[tileColor(t)] }}
      aria-label={isJoker(t) ? "조커" : undefined}
      disabled={!mine}
      onClick={() => toggle(t)}
    >
      <Art id={isJoker(t) ? "rummy-joker" : "rummy-tile"} color={inks[tileColor(t)]} />
      {!isJoker(t) && <span>{tileNumber(t)}</span>}
    </button>
  );

  return (
    <div className="game tile-rummy">
      <div className="status-line">
        {players.map((p, i) => (
          <span key={p.userId} className={view.turn === i ? "now" : ""}>
            <Avatar seat={i} />
            <b>{view.counts[i]}장</b>
            {view.opened[i] && <small>등록</small>}
          </span>
        ))}
        <span className="plain-chip">더미 {view.pool}</span>
      </div>

      <div className="rummy-table">
        {sets.map((s, i) => (
          <div key={s.join("-")} className={`tile-set ${arrange(s) ? "" : "bad"}`}>
            {s.map(tile)}
            {mine && picked.length > 0 && !picked.every((t) => s.includes(t)) && (
              <button type="button" className="drop" onClick={() => move(i)}>
                여기로
              </button>
            )}
          </div>
        ))}
        {mine && picked.length > 0 && (
          <button type="button" className="drop new" onClick={() => move()}>
            새 세트로
          </button>
        )}
        {!sets.length && !picked.length && (
          <div className="empty">
            <Art id="penguin-sleep" />
            아직 바닥에 타일이 없습니다
          </div>
        )}
      </div>

      <div className="actions">
        {mine ? (
          <>
            <Btn
              disabled={!added || !valid || (!view.opened[you] && opening < view.firstMeld)}
              onClick={() => void act({ type: "play", sets })}
            >
              내려놓기{added ? ` (${added}장)` : ""}
            </Btn>
            {picked.some((t) => placed.has(t) && !original.has(t)) && (
              <Btn kind="plain" onClick={() => move(-1)}>
                패로 되돌리기
              </Btn>
            )}
            {sets !== view.table && (
              <Btn
                kind="plain"
                onClick={() => {
                  setSets(view.table);
                  setPicked([]);
                }}
              >
                처음으로
              </Btn>
            )}
            <Btn kind="plain" disabled={added > 0} onClick={() => void act({ type: "draw" })}>
              {view.pool ? "한 장 가져가기" : "넘기기"}
            </Btn>
          </>
        ) : null}
        <p className="hint">
          {over
            ? ""
            : !mine
              ? `${players[view.turn]?.name}님 차례`
              : !view.opened[you]
                ? `첫 등록: 내 패만으로 30 이상 (지금 ${opening})`
                : "타일을 고른 뒤 놓을 곳을 누르세요. 바닥 타일도 옮길 수 있습니다."}
        </p>
      </div>

      <div className="rack">{hand.map(tile)}</div>
      <div className="segments small">
        {(["color", "number"] as const).map((s) => (
          <button
            type="button"
            key={s}
            className={sort === s ? "on" : ""}
            onClick={() => setSort(s)}
          >
            {s === "color" ? "색 순서" : "숫자 순서"}
          </button>
        ))}
      </div>
    </div>
  );
}
