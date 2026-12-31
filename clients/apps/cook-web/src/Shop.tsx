import type { ReactNode } from "react";
import {
  boostChance,
  boostPrices,
  buyBoost,
  buyRow,
  type Game,
  isTool,
  levelOf,
  nameOf,
  rowPrice,
  rowsOf,
  toolNames,
} from "./game";
import { Picture } from "./Sprite";
import { Coins } from "./Status";
import { t } from "./text";

/** 지금 살 수 있는 것이 있는가. */
export const canBuy = (game: Game) =>
  buyRow(game) !== game || owned(game).some((tool) => buyBoost(game, tool) !== game);

const owned = (game: Game) => toolNames.filter((tool) => game.cells.some((c) => c?.kind === tool));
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
        <h2>{t("top.shop")}</h2>
        <Coins count={game.coins} />
      </div>
      <ul>
        <Ware
          icon={<span className="grid-icon" />}
          name={t("shop.row")}
          about={row ? t("shop.row_about", rows, rows + 1) : t("shop.row_max")}
          price={row?.coins}
          note={locked ? t("common.level_from", row.level) : undefined}
          disabled={buyRow(game) === game}
          onBuy={() => onBuy(buyRow(game))}
        />
        {owned(game).map((tool) => {
          const boost = game.boosts[tool];
          return (
            <Ware
              key={tool}
              icon={<Picture name={`${tool}${best(game, tool)}`} />}
              name={t("shop.boost", nameOf({ kind: tool, level: 1 }))}
              about={
                boost < boostPrices.length
                  ? t("shop.boost_about", percent(boost), percent(boost + 1))
                  : t("shop.boost_max", percent(boost))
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
          aria-label={[t("shop.price_label", props.name, props.price), props.note]
            .filter(Boolean)
            .join(", ")}
          onClick={props.onBuy}
        >
          {props.note ?? <Coins count={props.price} />}
        </button>
      )}
    </li>
  );
}
