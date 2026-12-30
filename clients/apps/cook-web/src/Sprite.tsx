import { flushSync } from "react-dom";
import { createRoot } from "react-dom/client";
import { drawings } from "./drawings";
import { isDish, isTool, type Kind, keyOf } from "./game";

/** 테두리 색으로 종류가 갈린다: 재료는 크림색, 요리는 분홍 네온, 도구는 하늘색 네온. */
const rims = { food: "#fff1d8", dish: "#ff8cc3", tool: "#6fcbf5" };

/**
 * 그림마다 테두리를 두른 SVG 이미지 주소를 한 번만 만든다. 판에 놓인 수십 개가 <img> 라
 * 브라우저가 한 번 그린 것을 다시 쓰고, 움직일 때도 도형을 다시 계산하지 않는다.
 */
function bake() {
  const host = document.createElement("div");
  const root = createRoot(host);
  const names = Object.keys(drawings);
  flushSync(() =>
    root.render(
      names.map((name) => {
        const [, kind, level] = /^(.+?)(\d*)$/.exec(name) ?? [];
        const item = { kind: kind as Kind, level: Number(level) };
        const rim = isTool(item.kind) ? rims.tool : isDish(item) ? rims.dish : rims.food;
        return (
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
            <g filter="url(#r)">{drawings[name]}</g>
          </svg>
        );
      }),
    ),
  );
  const urls = new Map(
    [...host.children].map((svg, i) => [
      names[i],
      `data:image/svg+xml,${encodeURIComponent(svg.outerHTML)}`,
    ]),
  );
  root.unmount();
  return urls;
}
const urls = bake();

/** 아직 못 본 것은 그림자로. */
export function Art({ kind, level, hidden }: { kind: Kind; level: number; hidden?: boolean }) {
  return (
    <img
      src={urls.get(keyOf(kind, level))}
      alt=""
      draggable={false}
      decoding="async"
      className={hidden ? "art hidden" : "art"}
    />
  );
}
