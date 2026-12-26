import { useState } from "react";

export interface BeforeAfterProps {
  before: string;
  after: string;
  /** 너비 / 높이 */
  ratio: number;
  labels: { before: string; after: string; slider: string };
}

/** 같은 자리의 전후 사진을 겹쳐 놓고 가운데 선을 끌어 비교한다. 키보드의 좌우 화살표로도 움직인다. */
export function BeforeAfter({ before, after, ratio, labels }: BeforeAfterProps) {
  const [at, setAt] = useState(50);
  return (
    <div className="neo-compare" style={{ aspectRatio: ratio }}>
      <img src={after} alt={labels.after} />
      <img src={before} alt={labels.before} style={{ clipPath: `inset(0 ${100 - at}% 0 0)` }} />
      <span className="neo-compare-label">{labels.before}</span>
      <span className="neo-compare-label neo-compare-after">{labels.after}</span>
      <i style={{ left: `${at}%` }} />
      <input
        type="range"
        min={0}
        max={100}
        value={at}
        aria-label={labels.slider}
        onChange={(e) => setAt(Number(e.target.value))}
      />
    </div>
  );
}
