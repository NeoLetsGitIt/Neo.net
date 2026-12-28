import { type CSSProperties, useEffect, useState } from "react";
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
const buildings = ["빈 땅", "별장", "빌딩", "호텔"];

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
      ? `${players[view.turn]?.name}님 차례`
      : view.phase === "roll"
        ? view.stuck[you]
          ? "안개에 묶였습니다. 같은 눈이 나오면 풀립니다"
          : "주사위를 굴리세요"
        : view.phase === "buy"
          ? `${name}을(를) 살까요?`
          : view.phase === "build"
            ? `${name}에 건물을 올릴까요?`
            : view.phase === "sell"
              ? `${view.cost}만이 필요합니다. 팔 땅을 누르세요`
              : view.phase === "festival"
                ? "축제를 열 내 땅을 누르세요 (통행료 두 배)"
                : "전세기가 기다립니다. 갈 곳을 누르세요";

  return (
    <div className="game world-estate">
      <div className="status-line">
        <b className="plain-chip">
          {view.round} / {view.rounds} 바퀴
        </b>
        {players.map((p, i) => (
          <span key={p.userId} className={view.turn === i && !over ? "now" : ""}>
            <Avatar seat={i} mood={view.out[i] ? "sad" : "idle"} />
            <b>{view.out[i] ? "파산" : `${view.money[i]}만`}</b>
            {!view.out[i] && <small>재산 {view.wealth[i]}</small>}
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
              aria-label={`${tile.name}${owner >= 0 ? ` 주인 ${players[owner]?.name} ${buildings[level]}` : ""}`}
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
              <span>{tile.name.replace(" 바다", "")}</span>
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
                <Btn onClick={() => void act({ type: "roll" })}>주사위 굴리기</Btn>
              )}
              {view.phase === "roll" && (view.stuck[you] ?? 0) > 0 && (
                <Btn
                  kind="plain"
                  disabled={(view.money[you] ?? 0) < view.fee}
                  onClick={() => void act({ type: "fee" })}
                >
                  {view.fee}만 내고 나가기
                </Btn>
              )}
              {(view.phase === "buy" || view.phase === "build") && (
                <>
                  <Btn onClick={() => void act({ type: view.phase })}>
                    {view.phase === "buy" ? "사기" : "짓기"} {view.cost}만
                  </Btn>
                  <Btn kind="plain" onClick={() => void act({ type: "skip" })}>
                    넘기기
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
                      ? `팔기 +${view.sale[look]}만`
                      : "팔기"
                    : view.phase === "festival"
                      ? "축제 열기"
                      : "날아가기"}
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
          : `땅값 ${land.price}만`}
      </span>
      <span>통행료 {view.rent[tile]}만</span>
    </div>
  );
}
