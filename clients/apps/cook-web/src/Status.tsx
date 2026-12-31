import type { ReactNode, RefObject } from "react";
import { type Game, levelOf } from "./game";
import { locale, t } from "./text";

export const Coins = ({ count, at }: { count: number; at?: RefObject<HTMLSpanElement | null> }) => (
  <span className="coins" ref={at}>
    <i className="coin" aria-hidden="true" />
    <span className="sr">{t("common.coins_label")}</span>
    {/* 값이 바뀔 때마다 새로 그려 통통 튄다 */}
    <b key={count}>{count.toLocaleString(locale)}</b>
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
      <span className="level">{t("common.level", level)}</span>
      <progress value={left} max={need} aria-label={t("status.next_level", need - left)} />
      <Coins count={game.coins} at={coins} />
      {props.children}
    </div>
  );
}
