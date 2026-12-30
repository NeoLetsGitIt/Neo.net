const star = "M0-12 3.5-4 12-3.5 5.5 2 7.5 11 0 6-7.5 11-5.5 2-12-3.5-3.5-4Z";
const levels = [1, 2, 3];
/** 도구의 단계: 별 1 · 2 · 3개. */
const stars = levels.map((level) =>
  levels
    .slice(0, level)
    .map((n) => (
      <path
        key={n}
        transform={`translate(${50 + (n - (level + 1) / 2) * 24} 88)`}
        d={star}
        fill="#ffd21f"
        stroke="#7a4a00"
        strokeWidth="2.5"
        strokeLinejoin="round"
      />
    )),
);
/** 입체 아이콘인 도구 위에 얹는 별 ("stars2"). */
export const starDrawings = Object.fromEntries(stars.map((body, i) => [`stars${i + 1}`, body]));
