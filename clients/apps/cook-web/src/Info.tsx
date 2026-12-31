import type { ReactNode } from "react";
import {
  type Chain,
  foodOf,
  type Game,
  guestName,
  type Item,
  isDish,
  isMix,
  isTool,
  keyOf,
  mixesWith,
  nameOf,
  type Order,
  priceOf,
  tools,
  topLevel,
  topToolLevel,
} from "./game";
import { MixButton } from "./Orders";
import { Art } from "./Sprite";
import { Coins } from "./Status";
import { t } from "./text";

type OnMix = (from: number, to: number) => void;

export function ItemInfo(props: {
  game: Game;
  item: Item;
  message: string;
  onClear(): void;
  onMix: OnMix;
  /** 대전에는 코인이 없어 요리도 버린다. */
  noCoins?: boolean;
}) {
  const { game, item, message, onClear, onMix, noCoins } = props;
  const { kind } = item;
  if (isTool(kind)) {
    const gives = tools[kind].map((chain) => nameOf({ kind: chain, level: 1 })).join("·");
    const about = item.level < topToolLevel ? "info.tool_more" : "info.tool_best";
    return (
      <Panel title={nameOf(item)}>
        <p>{message || t(about, gives)}</p>
      </Panel>
    );
  }
  const key = keyOf(kind, item.level);
  const partners = mixesWith(item);
  return (
    <Panel
      title={nameOf(item)}
      action={
        <button
          type="button"
          className={isDish(item) && !noCoins ? "serve" : "quiet"}
          onClick={onClear}
        >
          {isDish(item) && !noCoins ? (
            <>
              {t("info.sell")} <Coins count={priceOf(item)} />
            </>
          ) : (
            t("info.throw")
          )}
        </button>
      }
    >
      {isMix(kind) ? (
        <div className="mixes">
          <MixButton game={game} dish={key} onMix={onMix} />
        </div>
      ) : (
        <Steps kind={kind} found={game.found} at={item.level} />
      )}
      {partners.length > 0 && (
        <div className="mixes">
          {partners.map((mix) => (
            <MixButton
              key={mix.kind}
              game={game}
              dish={`${mix.kind}1`}
              without={key}
              onMix={onMix}
            />
          ))}
        </div>
      )}
    </Panel>
  );
}

export function OrderInfo(props: { game: Game; order: Order; onSkip?(): void; onMix: OnMix }) {
  const { game, order } = props;
  return (
    <Panel
      title={guestName(order.guest)}
      action={
        props.onSkip && (
          <button type="button" className="quiet" onClick={props.onSkip}>
            {t("info.other_guest")}
          </button>
        )
      }
    >
      {order.wants.map((key, i) => {
        const { kind, level } = foodOf(key);
        return (
          // biome-ignore lint/suspicious/noArrayIndexKey: 같은 요리를 둘 시킬 수 있고 차례는 바뀌지 않는다
          <div key={i} className="want-line">
            <span>{nameOf({ kind, level })}</span>
            {isMix(kind) ? (
              <MixButton game={game} dish={key} onMix={props.onMix} />
            ) : (
              !isTool(kind) && <Steps kind={kind} found={[...game.found, key]} at={level} />
            )}
          </div>
        );
      })}
    </Panel>
  );
}

const Panel = (props: { title: string; action?: ReactNode; children: ReactNode }) => (
  <>
    <div className="line">
      <h2>{props.title}</h2>
      {props.action}
    </div>
    {props.children}
  </>
);

/** 한 갈래의 여섯 단계. 아직 못 만든 것은 그림자. */
function Steps({ kind, found, at }: { kind: Chain; found: string[]; at: number }) {
  return (
    <ol className="steps">
      {Array.from({ length: topLevel }, (_, i) => {
        const food = { kind, level: i + 1 };
        const key = keyOf(kind, food.level);
        const known = found.includes(key);
        return (
          <li key={key} className={food.level === at ? "now" : undefined}>
            <Art food={food} hidden={!known} />
            <span className="sr">{known ? nameOf(food) : t("info.unknown")}</span>
          </li>
        );
      })}
    </ol>
  );
}
