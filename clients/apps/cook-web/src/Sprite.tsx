import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { type Food, foodOf, isTool, keyOf } from "./game";
import { guestDrawings } from "./guests";
import { icons, movingIcons } from "./icons";
import { starDrawings } from "./stars";

/**
 * 직접 그린 손님과 별: 테두리를 두른 SVG 이미지 주소를 한 번만 만든다. 판에 놓인 수십 개가 <img> 라
 * 브라우저가 한 번 그린 것을 다시 쓰고, 움직일 때도 도형을 다시 계산하지 않는다.
 */
function bake() {
  const sprites = [
    ...Object.entries(starDrawings).map(([name, body]) => ({ name, body, rim: "#6fcbf5" })),
    ...guestDrawings.map((body, i) => ({ name: `guest${i}`, body, rim: "#fff1d8" })),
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

/** 아이콘을 미리 받아 둔다. 처음 나온 것이 늦게 보이지 않고, 연결이 끊겨도 그림이 나온다. */
const ready: HTMLImageElement[] = [];
window.addEventListener("load", () => {
  for (const url of Object.values(icons)) {
    const image = new Image();
    image.src = url;
    ready.push(image);
  }
});

interface PictureProps {
  name: string;
  /** 아직 못 본 것은 그림자로. */
  hidden?: boolean;
  /** 움직이는 아이콘이 있으면 그것으로. 움직임을 줄인 기기에서는 받지도 않는다. */
  moving?: boolean;
}
/** 이름으로 그린다 ("wheat4", "guest2"). 손님만 직접 그린 그림이다. */
export function Picture({ name, hidden, moving }: PictureProps) {
  const food = foodOf(name);
  if (isTool(food.kind))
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
