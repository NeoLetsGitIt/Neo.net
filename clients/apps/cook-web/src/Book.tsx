import {
  dishes,
  type Food,
  foodOf,
  foundDishes,
  type Game,
  grownDishes,
  isMix,
  keyOf,
  mixedDishes,
  mixes,
  nameOf,
} from "./game";
import { Art, Picture } from "./Sprite";
import { t } from "./text";

export function Book({ game }: { game: Game }) {
  return (
    <div className="book">
      <h2>{t("book.title", foundDishes(game), dishes.length)}</h2>
      <Page title={t("book.grown")} list={grownDishes} game={game} />
      <Page title={t("book.mixed")} list={mixedDishes} game={game} />
    </div>
  );
}

function Page({ title, list, game }: { title: string; list: Food[]; game: Game }) {
  const seen = (key: string) => game.found.includes(key);
  const count = list.filter((d) => seen(keyOf(d.kind, d.level))).length;
  return (
    <>
      <h3>
        {title} <span>{`${count}/${list.length}`}</span>
      </h3>
      <ul>
        {list.map((dish) => {
          const key = keyOf(dish.kind, dish.level);
          const known = seen(key);
          const times = game.served[key] ?? 0;
          return (
            <li key={key} className={known ? "known" : undefined}>
              <Art food={dish} hidden={!known} />
              <span>{known ? nameOf(dish) : "?"}</span>
              {isMix(dish.kind) && (
                <span className="from">
                  {mixes[dish.kind].map((of) => (
                    <span key={of}>
                      <Picture name={of} hidden={!seen(of)} />
                      <span className="sr">
                        {seen(of) ? nameOf(foodOf(of)) : t("book.unknown")}
                      </span>
                    </span>
                  ))}
                </span>
              )}
              {times > 0 && <small>{t("book.served", times)}</small>}
            </li>
          );
        })}
      </ul>
    </>
  );
}
