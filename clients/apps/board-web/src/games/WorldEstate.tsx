import { type CSSProperties, useEffect, useState } from "react";
import { t as say } from "../text";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, Die, seatColor } from "../ui";

interface Tile {
  name: string;
  kind: string;
  group: number;
  price: number;
}

interface View {
  tiles: Tile[];
  owner: number[];
  level: number[];
  rent: number[];
  sale: number[];
  festival: number;
  at: number[];
  money: number[];
  wealth: number[];
  out: boolean[];
  stuck: number[];
  turn: number;
  phase: string;
  dice: number[];
  rolls: number;
  round: number;
  rounds: number;
  cost: number;
  fee: number;
  card: string | null;
}

/** 도시 여섯 색과 바다. */
const groups = ["#c07a3a", "#4fb6e8", "#e56bb0", "#f0a000", "#46bf72", "#7a5ad1", "#1ea3a8"];
const buildings = [
  say("world_estate.empty_land"),
  say("world_estate.villa"),
  say("world_estate.building"),
  say("world_estate.hotel"),
];

/** 8×8 판의 둘레: 왼쪽 위에서 시계 방향으로. */
const cell = (tile: number): [column: number, row: number] => {
  const side = Math.floor(tile / 7);
  const step = tile % 7;
  if (side === 0) return [step, 0];
  if (side === 1) return [7, step];
  if (side === 2) return [7 - step, 7];
  return [0, 7 - step];
};

/** 말이 한 칸씩 걸어간다. 멀리 날아갈 때(전세기 · 안개 공항)는 바로 옮긴다. */
function useWalk(at: number[], tiles: number) {
  const [shown, setShown] = useState(at);
  const goal = at.join();
  useEffect(() => {
    const to = goal.split(",").map(Number);
    const step = () =>
      setShown((now) =>
        now.map((s, i) => {
          const far = ((to[i] ?? s) - s + tiles) % tiles;
          return far === 0 || far > 12 ? (to[i] ?? s) : (s + 1) % tiles;
        }),
      );
    step();
    const timer = setInterval(step, 170);
    const stop = setTimeout(() => clearInterval(timer), 170 * 14);
    return () => {
      clearInterval(timer);
      clearTimeout(stop);
    };
  }, [goal, tiles]);
  return shown;
}

export function WorldEstate({ view, you, players, act, over }: GameProps<View>) {
  const [look, setLook] = useState<number | null>(null);
  const shown = useWalk(view.at, view.tiles.length);
  const mine = view.turn === you && !over;
  const here = view.at[view.turn] ?? 0;
  // biome-ignore lint/correctness/useExhaustiveDependencies: 차례나 할 일이 바뀌면 보던 땅을 접는다
  useEffect(() => setLook(null), [view.turn, view.phase, view.rolls]);

  const can = (t: number) => {
    if (!mine) return false;
    if (view.phase === "fly") return t !== here;
    return (view.phase === "sell" || view.phase === "festival") && view.owner[t] === you;
  };
  const focus = look ?? (view.phase === "buy" || view.phase === "build" ? here : null);
  const picked = look !== null && can(look);
  const name = view.tiles[here]?.name;
  const guide = over
    ? ""
    : !mine
      ? say("common.turn_of", players[view.turn]?.name)
      : view.phase === "roll"
        ? view.stuck[you]
          ? say("world_estate.hint_fog")
          : say("world_estate.hint_roll")
        : view.phase === "buy"
          ? say("world_estate.ask_buy", name)
          : view.phase === "build"
            ? say("world_estate.ask_build", name)
            : view.phase === "sell"
              ? say("world_estate.hint_sell", view.cost)
              : view.phase === "festival"
                ? say("world_estate.hint_festival")
                : say("world_estate.hint_fly");

  return (
    <div className="game world-estate">
      <div className="status-line">
        <b className="plain-chip">{say("world_estate.round", view.round, view.rounds)}</b>
        {players.map((p, i) => (
          <span key={p.userId} className={view.turn === i && !over ? "now" : ""}>
            <Avatar seat={i} mood={view.out[i] ? "sad" : "idle"} />
            <b>
              {view.out[i]
                ? say("world_estate.bankrupt_mark")
                : say("world_estate.money", view.money[i])}
            </b>
            {!view.out[i] && <small>{say("world_estate.wealth", view.wealth[i])}</small>}
          </span>
        ))}
      </div>

      <div className="world-board">
        {view.tiles.map((tile, t) => {
          const [column, row] = cell(t);
          const owner = view.owner[t] ?? -1;
          const style = {
            gridColumn: column + 1,
            gridRow: row + 1,
            "--group": groups[tile.group] ?? "transparent",
            "--owner": owner >= 0 ? seatColor(owner) : "transparent",
          } as CSSProperties;
          const level = view.level[t] ?? 0;
          return (
            <button
              type="button"
              key={t}
              style={style}
              className={`world-tile ${tile.kind} ${owner >= 0 ? "owned" : ""} ${can(t) ? "can" : ""} ${look === t ? "picked" : ""}`}
              onClick={() => setLook(look === t ? null : t)}
              aria-label={`${tile.name}${owner >= 0 ? say("world_estate.owner_label", players[owner]?.name, buildings[level]) : ""}`}
            >
              {tile.price > 0 && tile.kind === "city" ? (
                level > 0 && owner >= 0 ? (
                  <Art id={`house-${level}`} color={seatColor(owner)} className="world-house" />
                ) : null
              ) : (
                <Art
                  id={`world-${tile.kind === "resort" ? "sea" : tile.kind}`}
                  className="world-art"
                />
              )}
              <span>{tile.name.replace(say("world_estate.sea_mark"), "")}</span>
              {tile.price > 0 && <small>{owner >= 0 ? view.rent[t] : tile.price}</small>}
              {view.festival === t && <Art id="world-festival" className="world-party" />}
            </button>
          );
        })}
        {shown.map((t, i) => {
          if (view.out[i]) return null;
          const [column, row] = cell(t);
          return (
            <span
              key={players[i]?.userId}
              className={`world-pawn ${view.turn === i && !over ? "now" : ""}`}
              style={{
                left: `${(column + 0.3 + (i % 2) * 0.4) * 12.5}%`,
                top: `${(row + 0.3 + Math.floor(i / 2) * 0.36) * 12.5}%`,
              }}
            >
              <Avatar seat={i} />
            </span>
          );
        })}
        <div className="world-center">
          {view.dice.length > 0 && (
            <div className="rolled" key={view.rolls}>
              {view.dice.map((d, i) => (
                <Die key={i} value={d} color={seatColor(view.turn)} size={46} />
              ))}
            </div>
          )}
          {focus !== null && (view.tiles[focus]?.price ?? 0) > 0 ? (
            <Deed view={view} tile={focus} owner={players[view.owner[focus] ?? -1]?.name} />
          ) : (
            view.card && <p className="world-card">{view.card}</p>
          )}
          <p className="hint">{guide}</p>
          {mine && (
            <div className="actions">
              {view.phase === "roll" && (
                <Btn onClick={() => void act({ type: "roll" })}>{say("world_estate.roll")}</Btn>
              )}
              {view.phase === "roll" && (view.stuck[you] ?? 0) > 0 && (
                <Btn
                  kind="plain"
                  disabled={(view.money[you] ?? 0) < view.fee}
                  onClick={() => void act({ type: "fee" })}
                >
                  {say("world_estate.pay_fog", view.fee)}
                </Btn>
              )}
              {(view.phase === "buy" || view.phase === "build") && (
                <>
                  <Btn onClick={() => void act({ type: view.phase })}>
                    {say(
                      "world_estate.cost_with",
                      view.phase === "buy" ? say("world_estate.buy") : say("world_estate.build"),
                      view.cost,
                    )}
                  </Btn>
                  <Btn kind="plain" onClick={() => void act({ type: "skip" })}>
                    {say("common.pass")}
                  </Btn>
                </>
              )}
              {["sell", "festival", "fly"].includes(view.phase) && (
                <Btn
                  disabled={!picked}
                  onClick={() => picked && void act({ type: view.phase, tile: look })}
                >
                  {view.phase === "sell"
                    ? picked
                      ? say("world_estate.sell_for", view.sale[look])
                      : say("world_estate.sell")
                    : view.phase === "festival"
                      ? say("world_estate.hold_festival")
                      : say("world_estate.fly")}
                </Btn>
              )}
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

function Deed({ view, tile, owner }: { view: View; tile: number; owner?: string }) {
  const land = view.tiles[tile];
  if (!land) return null;
  return (
    <div className="deed" style={{ "--group": groups[land.group] } as CSSProperties}>
      <b>{land.name}</b>
      <span>
        {owner
          ? `${owner}${land.kind === "city" ? ` · ${buildings[view.level[tile] ?? 0]}` : ""}`
          : say("world_estate.land_price", land.price)}
      </span>
      <span>{say("world_estate.rent", view.rent[tile])}</span>
    </div>
  );
}
