import type { ReactNode } from "react";
import {
  boostChance,
  boostPrices,
  buyBoost,
  buyRow,
  type Game,
  isTool,
  levelOf,
  rowPrice,
  rowsOf,
  toolNames,
  tools,
} from "./game";
import { Picture } from "./Sprite";
import { Coins } from "./Status";

/** 지금 살 수 있는 것이 있는가. */
export const canBuy = (game: Game) =>
  buyRow(game) !== game || owned(game).some((tool) => buyBoost(game, tool) !== game);

const owned = (game: Game) => toolNames.filter((t) => game.cells.some((c) => c?.kind === t));
const best = (game: Game, tool: string) =>
  Math.max(...game.cells.flatMap((c) => (c && isTool(c.kind) && c.kind === tool ? [c.level] : [])));
const percent = (boost: number) => `${Math.round(boost * boostChance * 100)}%`;

export function Shop({ game, onBuy }: { game: Game; onBuy(next: Game): void }) {
  const row = rowPrice(game);
  const rows = rowsOf(game);
  const locked = row && levelOf(game.xp).level < row.level;
  return (
    <div className="shop">
      <div className="line">
        <h2>가게 늘리기</h2>
        <Coins count={game.coins} />
      </div>
      <ul>
        <Ware
          icon={<span className="grid-icon" />}
          name="판 한 줄 늘리기"
          about={row ? `${rows}줄에서 ${rows + 1}줄로` : "가장 넓은 판이에요"}
          price={row?.coins}
          note={locked ? `레벨 ${row.level}부터` : undefined}
          disabled={buyRow(game) === game}
          onBuy={() => onBuy(buyRow(game))}
        />
        {owned(game).map((tool) => {
          const boost = game.boosts[tool];
          return (
            <Ware
              key={tool}
              icon={<Picture name={`${tool}${best(game, tool)}`} />}
              name={`${tools[tool].name} 강화`}
              about={
                boost < boostPrices.length
                  ? `두 개 나올 확률 ${percent(boost)} → ${percent(boost + 1)}`
                  : `두 개 나올 확률 ${percent(boost)}, 끝까지 강화했어요`
              }
              price={boostPrices[boost]}
              disabled={buyBoost(game, tool) === game}
              onBuy={() => onBuy(buyBoost(game, tool))}
            />
          );
        })}
      </ul>
    </div>
  );
}

function Ware(props: {
  icon: ReactNode;
  name: string;
  about: string;
  price: number | undefined;
  note?: string;
  disabled: boolean;
  onBuy(): void;
}) {
  return (
    <li>
      <span className="ware-icon">{props.icon}</span>
      <div>
        <h3>{props.name}</h3>
        <p>{props.about}</p>
      </div>
      {props.price !== undefined && (
        <button
          type="button"
          className="serve"
          disabled={props.disabled}
          aria-label={`${props.name}, 코인 ${props.price}개${props.note ? `, ${props.note}` : ""}`}
          onClick={props.onBuy}
        >
          {props.note ?? <Coins count={props.price} />}
        </button>
      )}
    </li>
  );
}
