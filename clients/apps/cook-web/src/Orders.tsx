import {
  foodOf,
  type Game,
  guestName,
  isMix,
  mixes,
  nameOf,
  ready,
  rewardOf,
  whereIs,
} from "./game";
import { Picture } from "./Sprite";
import { Coins } from "./Status";
import { t } from "./text";

/** 창가에 앉은 손님들. 누르면 만드는 법을 보여 주고, 다 준비되었으면 바로 낸다. */
export function Orders(props: {
  game: Game;
  selected: number | null;
  onPick(id: number): void;
  onServe(id: number, card: Element): void;
  /** 코인 대신 줄 것 (대전의 "1점"). */
  prize?: string;
}) {
  const { game, selected, onPick, onServe, prize } = props;
  return (
    <section className="orders" aria-label={t("order.title")}>
      {game.orders.map((order) => {
        const isReady = ready(game, order) !== null;
        const names = order.wants.map((key) => nameOf(foodOf(key))).join(", ");
        const reward = rewardOf(order);
        return (
          <button
            key={order.id}
            type="button"
            data-order={order.id}
            className={["order", isReady && "ready", selected === order.id && "selected"]
              .filter(Boolean)
              .join(" ")}
            aria-label={t(
              isReady ? "order.label_ready" : "order.label",
              guestName(order.guest),
              names,
              prize ?? t("common.coins", reward),
            )}
            onClick={(e) => (isReady ? onServe(order.id, e.currentTarget) : onPick(order.id))}
          >
            <span className="guest">
              <Picture name={`guest${order.guest}`} />
            </span>
            <span className={order.wants.length > 1 ? "wants two" : "wants"}>
              {order.wants.map((key, i) => (
                <span
                  // biome-ignore lint/suspicious/noArrayIndexKey: 같은 요리를 둘 시킬 수 있고 차례는 바뀌지 않는다
                  key={i}
                  className={whereIs(game, key) >= 0 ? "want have" : "want"}
                >
                  <Picture name={key} moving />
                </span>
              ))}
            </span>
            <span className="pay">
              {isReady ? <em>{t("order.serve")}</em> : null}
              {prize ? <b>{prize}</b> : <Coins count={reward} />}
            </span>
          </button>
        );
      })}
    </section>
  );
}

/** 섞는 법 한 줄. 두 재료가 다 판에 있으면 눌러서 바로 섞는다. */
export function MixButton(props: {
  game: Game;
  dish: string;
  /** 이미 고른 재료는 빼고 보여 준다. */
  without?: string;
  onMix(from: number, to: number): void;
}) {
  const { game, dish, without } = props;
  const { kind } = foodOf(dish);
  if (!isMix(kind)) return null;
  const of = mixes[kind];
  const [a, b] = of.map((key) => whereIs(game, key));
  const canMix = a !== undefined && b !== undefined && a >= 0 && b >= 0;
  const known = game.found.includes(dish);
  const shown = without === undefined ? of : of.filter((key) => key !== without);
  const names = shown.map((key) => nameOf(foodOf(key))).join(t("mix.plus"));
  return (
    <button
      type="button"
      className={canMix ? "mix can" : "mix"}
      aria-disabled={!canMix}
      aria-label={t(
        canMix ? "mix.label_ready" : "mix.label",
        names,
        known ? nameOf(foodOf(dish)) : t("mix.unknown"),
      )}
      onClick={() => canMix && props.onMix(a, b)}
    >
      {shown.map((key, i) => (
        <span key={key}>
          {(i > 0 || without !== undefined) && "+"}
          <Picture name={key} hidden={!game.found.includes(key)} />
        </span>
      ))}
      <span>
        =
        <Picture name={dish} hidden={!known && without !== undefined} />
      </span>
    </button>
  );
}
