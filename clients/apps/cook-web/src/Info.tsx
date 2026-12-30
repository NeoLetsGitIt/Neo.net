import type { ReactNode } from "react";
import {
  type Chain,
  chains,
  foodOf,
  type Game,
  guests,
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
  topToolLevel,
} from "./game";
import { MixButton } from "./Orders";
import { Art } from "./Sprite";
import { Coins } from "./Status";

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
    const { name, gives } = tools[kind];
    return (
      <Panel title={name}>
        <p>
          {message ||
            `눌러서 ${gives.map((g) => chains[g][0]).join("·")} 갈래를 꺼내요. ${
              item.level < topToolLevel
                ? "둘을 합치면 더 좋은 재료도 나와요."
                : "가장 좋은 도구예요!"
            }`}
        </p>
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
              팔기 <Coins count={priceOf(item)} />
            </>
          ) : (
            "버리기"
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
      title={guests[order.guest] ?? "손님"}
      action={
        props.onSkip && (
          <button type="button" className="quiet" onClick={props.onSkip}>
            다른 손님 받기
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
      {chains[kind].map((name, i) => {
        const known = found.includes(keyOf(kind, i + 1));
        return (
          <li key={name} className={i + 1 === at ? "now" : undefined}>
            <Art food={{ kind, level: i + 1 }} hidden={!known} />
            <span className="sr">{known ? name : "아직 모름"}</span>
          </li>
        );
      })}
    </ol>
  );
}
