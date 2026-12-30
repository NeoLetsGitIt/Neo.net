import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { drawings, starDrawings } from "./drawings";
import { type Food, foodOf, isDish, isTool, keyOf } from "./game";
import { guestDrawings } from "./guests";
import { icons, movingIcons } from "./icons";

/** 그린 그림의 테두리 색으로 종류가 갈린다: 재료는 크림색, 요리는 분홍 네온, 도구는 하늘색 네온. */
const rims = { food: "#fff1d8", dish: "#ff8cc3", tool: "#6fcbf5" };

/**
 * 그림마다 테두리를 두른 SVG 이미지 주소를 한 번만 만든다. 판에 놓인 수십 개가 <img> 라
 * 브라우저가 한 번 그린 것을 다시 쓰고, 움직일 때도 도형을 다시 계산하지 않는다.
 */
function bake() {
  const sprites = [
    ...Object.entries(drawings).map(([name, body]) => {
      const food = foodOf(name);
      return { name, body, rim: rims[isTool(food.kind) ? "tool" : isDish(food) ? "dish" : "food"] };
    }),
    ...Object.entries(starDrawings).map(([name, body]) => ({ name, body, rim: rims.tool })),
    ...guestDrawings.map((body, i) => ({ name: `guest${i}`, body, rim: rims.food })),
  ];
  const host = document.createElement("div");
  const root = createRoot(host);
  flushSync(() =>
    root.render(
      sprites.map(({ name, body, rim }) => (
        <svg key={name} xmlns="http://www.w3.org/2000/svg" viewBox="-7 -7 114 114">
          <title>{name}</title>
          <filter id="r" x="-15%" y="-15%" width="130%" height="130%">
            <feMorphology in="SourceAlpha" operator="dilate" radius="2.4" />
            <feGaussianBlur stdDeviation="0.9" />
            <feComponentTransfer result="edge">
              <feFuncA type="linear" slope="4" intercept="-1.2" />
            </feComponentTransfer>
            <feFlood floodColor={rim} />
            <feComposite in2="edge" operator="in" />
            <feMerge>
              <feMergeNode />
              <feMergeNode in="SourceGraphic" />
            </feMerge>
          </filter>
          <g filter="url(#r)">{body}</g>
        </svg>
      )),
    ),
  );
  const urls = new Map(
    [...host.children].map((svg, i) => [
      sprites[i]?.name,
      `data:image/svg+xml,${encodeURIComponent(svg.outerHTML)}`,
    ]),
  );
  root.unmount();
  return urls;
}
const urls = bake();

interface PictureProps {
  name: string;
  /** 아직 못 본 것은 그림자로. */
  hidden?: boolean;
  /** 움직이는 아이콘이 있으면 그것으로. 움직임을 줄인 기기에서는 받지도 않는다. */
  moving?: boolean;
}
/** 이름으로 그린다 ("wheat4", "guest2"). 입체 아이콘이 있으면 그것을, 없으면 그린 그림을 쓴다. */
export function Picture({ name, hidden, moving }: PictureProps) {
  const food = foodOf(name);
  if (icons[name] && isTool(food.kind))
    return (
      <span className="art starred">
        <img src={icons[name]} alt="" draggable={false} decoding="async" />
        <img src={urls.get(`stars${food.level}`)} alt="" draggable={false} />
      </span>
    );
  const still = (
    <img
      src={icons[name] ?? urls.get(name)}
      alt=""
      draggable={false}
      decoding="async"
      className={hidden ? "art hidden" : "art"}
    />
  );
  const motion = moving && !hidden && movingIcons[name];
  if (!motion) return still;
  return (
    <picture>
      <source srcSet={motion} media="(prefers-reduced-motion: no-preference)" />
      {still}
    </picture>
  );
}
export const Art = ({ food, ...rest }: { food: Food } & Omit<PictureProps, "name">) => (
  <Picture name={keyOf(food.kind, food.level)} {...rest} />
);
