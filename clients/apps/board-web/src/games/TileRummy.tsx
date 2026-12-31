import { useMemo, useState } from "react";
import { t as say } from "../text";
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
      aria-label={isJoker(t) ? say("tile_rummy.joker") : undefined}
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
            <b>{say("tile_rummy.hand_count", view.counts[i])}</b>
            {view.opened[i] && <small>{say("tile_rummy.melded_mark")}</small>}
          </span>
        ))}
        <span className="plain-chip">{say("tile_rummy.pool", view.pool)}</span>
      </div>

      <div className="rummy-table">
        {sets.map((s, i) => (
          <div key={s.join("-")} className={`tile-set ${arrange(s) ? "" : "bad"}`}>
            {s.map(tile)}
            {mine && picked.length > 0 && !picked.every((t) => s.includes(t)) && (
              <button type="button" className="drop" onClick={() => move(i)}>
                {say("tile_rummy.here")}
              </button>
            )}
          </div>
        ))}
        {mine && picked.length > 0 && (
          <button type="button" className="drop new" onClick={() => move()}>
            {say("tile_rummy.new_set")}
          </button>
        )}
        {!sets.length && !picked.length && (
          <div className="empty">
            <Art id="penguin-sleep" />
            {say("tile_rummy.table_empty")}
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
              {say("tile_rummy.play_with", added ? say("tile_rummy.count_mark", added) : "")}
            </Btn>
            {picked.some((t) => placed.has(t) && !original.has(t)) && (
              <Btn kind="plain" onClick={() => move(-1)}>
                {say("tile_rummy.take_back")}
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
                {say("tile_rummy.reset")}
              </Btn>
            )}
            <Btn kind="plain" disabled={added > 0} onClick={() => void act({ type: "draw" })}>
              {view.pool ? say("tile_rummy.draw_one") : say("common.pass")}
            </Btn>
          </>
        ) : null}
        <p className="hint">
          {over
            ? ""
            : !mine
              ? say("common.turn_of", players[view.turn]?.name)
              : !view.opened[you]
                ? say("tile_rummy.hint_meld", view.firstMeld, opening)
                : say("tile_rummy.hint_place")}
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
            {s === "color" ? say("tile_rummy.by_color") : say("tile_rummy.by_number")}
          </button>
        ))}
      </div>
    </div>
  );
}
