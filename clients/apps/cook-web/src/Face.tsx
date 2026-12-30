export const ink = "#4b2b2b";

/** 요리와 손님이 함께 쓰는 웃는 얼굴. */
export function Face({ x = 50, y = 50, s = 1 }: { x?: number; y?: number; s?: number }) {
  return (
    <g transform={`translate(${x} ${y}) scale(${s})`}>
      <ellipse cx="-15" cy="6" rx="4.5" ry="3" fill="#ff6f6f" opacity=".55" />
      <ellipse cx="15" cy="6" rx="4.5" ry="3" fill="#ff6f6f" opacity=".55" />
      <circle cx="-9" r="3.6" fill={ink} />
      <circle cx="9" r="3.6" fill={ink} />
      <circle cx="-7.8" cy="-1.4" r="1.3" fill="#fff" />
      <circle cx="10.2" cy="-1.4" r="1.3" fill="#fff" />
      <path
        d="M-4.5 4q4.5 6 9 0"
        fill="none"
        stroke={ink}
        strokeWidth="2.4"
        strokeLinecap="round"
      />
    </g>
  );
}
