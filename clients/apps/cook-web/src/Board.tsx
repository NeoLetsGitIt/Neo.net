import { useCellDrag } from "@neo/app/play";
import type { CSSProperties, RefObject } from "react";
import { canMerge, columns, type Item, isDish, isTool, mixFor, nameOf } from "./game";

import { Art } from "./Sprite";
import { t } from "./text";

/** 자리를 옮긴 것들이 어느 칸에서 왔나 (번호로). */
export interface Flight {
  from: Map<number, number>;
  /** 튀어나오지 않고 미끄러진다. */
  slides?: boolean;
}
/** 도구에서 튀어나온 것들. */
export const popped = (ids: number[], tool: number): Flight => ({
  from: new Map(ids.map((id) => [id, tool])),
});
/** 정리하기 전의 칸에서 미끄러져 온다. */
export const slid = (before: (Item | null)[]): Flight => ({
  from: new Map(before.flatMap((c, at) => (c ? [[c.id, at] as const] : []))),
  slides: true,
});

/** 판을 가지런히 하는 단추. `undo` 면 방금 한 정리를 되돌린다. */
export const SortButton = ({ undo, onClick }: { undo?: boolean; onClick(): void }) => (
  <button type="button" className="sort" onClick={onClick}>
    <svg viewBox="0 0 24 24" aria-hidden="true">
      <path
        d={
          undo
            ? "M9 5 4 10l5 5M4 10h10q6 0 6 5t-6 5h-3"
            : "M4 6h16M4 12h11M4 18h6m8-3v6m-3-3 3 3 3-3"
        }
      />
    </svg>
    {t(undo ? "common.undo" : "board.sort")}
  </button>
);

/** 재료를 끌어다 합치는 판. 혼자 할 때와 대전에서 함께 쓴다. */
export function Board(props: {
  ref: RefObject<HTMLDivElement | null>;
  cells: (Item | null)[];
  selected: number | null;
  /** 흔들어 보여 줄 짝. */
  pair?: [number, number] | null;
  flew: Flight | null;
  mergedId: number;
  onDrop(from: number, to: number): void;
  onTap(at: number): void;
}) {
  const { cells, selected, pair, flew, mergedId } = props;
  const drag = useCellDrag({ canDrag: (cell) => !!cells[cell], onDrop: props.onDrop });
  const dragged = drag.from === null ? null : cells[drag.from];
  return (
    <div className="board" ref={props.ref} onPointerDown={drag.onPointerDown}>
      {cells.map((item, at) => {
        const over = drag.over === at;
        const other = dragged && at !== drag.from ? item : null;
        const names = ["cell"];
        if (item && isTool(item.kind)) names.push("tool");
        else if (item && isDish(item)) names.push("dish");
        if (selected === at && item) names.push("selected");
        if (canMerge(dragged, other)) names.push(over ? "will-merge" : "match");
        else if (mixFor(dragged, other)) names.push(over ? "will-mix" : "mixes-with");
        else if (over) names.push("over");
        if (drag.from === at) names.push("dragging");
        if (pair?.includes(at) && !dragged) names.push("hint");
        const from = item ? flew?.from.get(item.id) : undefined;
        const flight =
          from === undefined || from === at
            ? undefined
            : ({
                "--x": (from % columns) - (at % columns),
                "--y": Math.floor(from / columns) - Math.floor(at / columns),
              } as CSSProperties);
        const merged = item?.id === mergedId;
        return (
          <button
            // biome-ignore lint/suspicious/noArrayIndexKey: 칸은 자리가 곧 이름이다
            key={at}
            type="button"
            className={names.join(" ")}
            data-cell={at}
            aria-label={item ? label(item) : t("board.empty")}
            onClick={() => props.onTap(at)}
          >
            {item && (
              <span key={item.id} data-drag>
                {merged && <Burst />}
                <span
                  className={
                    flight
                      ? flew?.slides
                        ? "item slide"
                        : "item fly"
                      : merged
                        ? "item merged"
                        : "item"
                  }
                  style={flight}
                >
                  <Art food={item} />
                </span>
              </span>
            )}
          </button>
        );
      })}
    </div>
  );
}

const label = (item: Item) =>
  isTool(item.kind) ? t("board.tool", nameOf(item), item.level) : nameOf(item);

const sparks = [0, 1, 2, 3, 4, 5, 6, 7];
const Burst = () => (
  <span className="burst" aria-hidden="true">
    {sparks.map((i) => (
      <i key={i} style={{ rotate: `${i * 45 + 20}deg` }} />
    ))}
  </span>
);
