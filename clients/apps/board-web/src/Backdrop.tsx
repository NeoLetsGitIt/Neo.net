import { type CSSProperties, memo } from "react";
import { themes } from "./art";
import { Art } from "./ui";

/** 화면 뒤의 하늘: 로비는 언덕, 게임 안에서는 그 게임 색과 물방울무늬. */
export const Backdrop = memo(function Backdrop({ game }: { game?: string }) {
  const [top, bottom] = themes[game ?? "lobby"] ?? ["#8fdcff", "#e2f8ff"];
  return (
    <div
      className={`sky ${game ? "dots" : ""}`}
      style={{ "--sky-1": top, "--sky-2": bottom } as CSSProperties}
      aria-hidden="true"
    >
      {!game && (
        <>
          <Art id="cloud" className="cloud one" />
          <Art id="cloud" className="cloud two" />
          <Art id="cloud" className="cloud three" />
          <Art id="hills" className="hills" />
        </>
      )}
    </div>
  );
});
