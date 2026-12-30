import type { ReactNode, RefObject } from "react";
import { type Game, levelOf } from "./game";

export const Coins = ({ count, at }: { count: number; at?: RefObject<HTMLSpanElement | null> }) => (
  <span className="coins" ref={at}>
    <i className="coin" aria-hidden="true" />
    <span className="sr">코인 </span>
    {/* 값이 바뀔 때마다 새로 그려 통통 튄다 */}
    <b key={count}>{count.toLocaleString("ko")}</b>
  </span>
);

export function Status(props: {
  game: Game;
  coins: RefObject<HTMLSpanElement | null>;
  children: ReactNode;
}) {
  const { game, coins } = props;
  const { level, left, need } = levelOf(game.xp);
  return (
    <div className="status">
      <span className="level">{`레벨 ${level}`}</span>
      <progress value={left} max={need} aria-label={`다음 레벨까지 ${need - left}`} />
      <Coins count={game.coins} at={coins} />
      {props.children}
    </div>
  );
}
