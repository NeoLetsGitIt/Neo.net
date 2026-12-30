import { useCellDrag } from "@neo/app/play";
import type { CSSProperties, RefObject } from "react";
import { canMerge, columns, type Item, isDish, isTool, mixFor, nameOf } from "./game";
import { Art } from "./Sprite";

/** 새로 놓인 것들과, 그것이 튀어나온 칸. */
export interface Flight {
  ids: number[];
  from: number;
}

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
        const from = item && flew?.ids.includes(item.id) ? flew.from : undefined;
        const flight =
          from === undefined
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
            aria-label={item ? label(item) : "빈 칸"}
            onClick={() => props.onTap(at)}
          >
            {item && (
              <span key={item.id} data-drag>
                {merged && <Burst />}
                <span
                  className={flight ? "item fly" : merged ? "item merged" : "item"}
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
  isTool(item.kind) ? `${nameOf(item)} ${item.level}단계, 눌러서 재료 꺼내기` : nameOf(item);

const sparks = [0, 1, 2, 3, 4, 5, 6, 7];
const Burst = () => (
  <span className="burst" aria-hidden="true">
    {sparks.map((i) => (
      <i key={i} style={{ rotate: `${i * 45 + 20}deg` }} />
    ))}
  </span>
);
