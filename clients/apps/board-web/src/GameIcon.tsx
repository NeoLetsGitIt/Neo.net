import type { ReactNode } from "react";

/** 게임마다 직접 그린 작은 그림. */
const icons: Record<string, { bg: string; art: ReactNode }> = {
  "tile-rummy": {
    bg: "#d9ead3",
    art: (
      <g fontWeight="800" fontSize="20" textAnchor="middle">
        <rect x="10" y="22" width="24" height="34" rx="5" fill="#fffaf0" stroke="#c9b98f" />
        <rect x="38" y="16" width="24" height="34" rx="5" fill="#fffaf0" stroke="#c9b98f" />
        <text x="22" y="45" fill="#d64545">
          7
        </text>
        <text x="50" y="39" fill="#2f7ed8">
          8
        </text>
      </g>
    ),
  },
  "fruit-bell": {
    bg: "#fde3cf",
    art: (
      <g>
        <path d="M16 48 a20 20 0 0 1 40 0 z" fill="#e8b73a" />
        <rect x="11" y="48" width="50" height="7" rx="3.5" fill="#7a5a18" />
        <circle cx="36" cy="25" r="5" fill="#7a5a18" />
        <path d="M54 18 l7 -5 M58 27 l8 -1" stroke="#d64545" strokeWidth="3" />
      </g>
    ),
  },
  "gem-merchant": {
    bg: "#dfe3f7",
    art: (
      <g stroke="#fff" strokeWidth="1.5" strokeLinejoin="round">
        <path d="M18 28 L28 16 H46 L56 28 L37 58 Z" fill="#3f6fd8" />
        <path d="M18 28 H56 M28 16 L32 28 L37 58 L42 28 L46 16" fill="none" />
      </g>
    ),
  },
  "secret-code": {
    bg: "#e4e4e4",
    art: (
      <g fontWeight="800" fontSize="22" textAnchor="middle">
        <rect x="11" y="18" width="24" height="38" rx="4" fill="#23272e" />
        <rect x="38" y="18" width="24" height="38" rx="4" fill="#fff" stroke="#9aa" />
        <text x="23" y="45" fill="#fff">
          ?
        </text>
        <text x="50" y="45" fill="#23272e">
          4
        </text>
      </g>
    ),
  },
  "color-cards": {
    bg: "#f6e1ea",
    art: (
      <g stroke="#fff" strokeWidth="2.5">
        <rect
          x="14"
          y="18"
          width="22"
          height="36"
          rx="5"
          fill="#e0a100"
          transform="rotate(-16 25 36)"
        />
        <rect x="26" y="15" width="22" height="36" rx="5" fill="#2e9e5b" />
        <rect
          x="38"
          y="18"
          width="22"
          height="36"
          rx="5"
          fill="#d64545"
          transform="rotate(16 49 36)"
        />
      </g>
    ),
  },
  "plane-spin": {
    bg: "#d5ecf7",
    art: (
      <g>
        <circle
          cx="36"
          cy="38"
          r="22"
          fill="none"
          stroke="#8bb9cf"
          strokeWidth="3"
          strokeDasharray="5 5"
        />
        <g transform="rotate(-18 40 20)">
          <rect x="22" y="15" width="34" height="11" rx="5.5" fill="#d64545" />
          <rect x="35" y="6" width="9" height="29" rx="4" fill="#f08a5d" />
          <rect x="20" y="11" width="6" height="17" rx="3" fill="#f08a5d" />
        </g>
      </g>
    ),
  },
  "bug-chase": {
    bg: "#efe6d2",
    art: (
      <g>
        <path
          d="M22 26 l-9 -5 M20 37 h-10 M22 48 l-9 6 M50 26 l9 -5 M52 37 h10 M50 48 l9 6"
          stroke="#5a3a1e"
          strokeWidth="3"
        />
        <ellipse cx="36" cy="38" rx="15" ry="20" fill="#8a5a2b" />
        <circle cx="36" cy="17" r="8" fill="#5a3a1e" />
        <path d="M36 24 V57" stroke="#5a3a1e" strokeWidth="2" />
      </g>
    ),
  },
  "dice-casino": {
    bg: "#f7e7c0",
    art: (
      <g>
        <rect
          x="14"
          y="20"
          width="32"
          height="32"
          rx="7"
          fill="#d64545"
          transform="rotate(-10 30 36)"
        />
        <circle cx="22" cy="29" r="3.4" fill="#fff" />
        <circle cx="30" cy="36" r="3.4" fill="#fff" />
        <circle cx="38" cy="43" r="3.4" fill="#fff" />
        <rect x="42" y="34" width="20" height="20" rx="5" fill="#2f7ed8" />
        <circle cx="52" cy="44" r="3" fill="#fff" />
      </g>
    ),
  },
  "wild-shootout": {
    bg: "#f3d9b8",
    art: (
      <g>
        <ellipse cx="36" cy="44" rx="27" ry="7" fill="#6d4320" />
        <path d="M20 43 q2 -24 10 -22 q6 4 12 0 q8 -2 10 22 z" fill="#8f5a2c" />
        <path d="M20 39 q16 6 32 0" stroke="#d64545" strokeWidth="4" fill="none" />
      </g>
    ),
  },
  "castle-roads": {
    bg: "#cfe3bd",
    art: (
      <g>
        <path d="M8 60 q22 -4 28 -16" stroke="#f7f3e6" strokeWidth="7" fill="none" />
        <path d="M22 44 V20 h6 v5 h5 v-5 h7 v5 h5 v-5 h6 v24 z" fill="#b5744a" />
        <path d="M32 44 v-8 a4.500 4.500 0 0 1 9 0 v8 z" fill="#5a3a1e" />
      </g>
    ),
  },
};

export function GameIcon({ id }: { id: string }) {
  const icon = icons[id];
  return (
    <svg className="game-icon" viewBox="0 0 72 72" aria-hidden="true">
      <rect width="72" height="72" rx="16" fill={icon?.bg ?? "#ddd"} />
      {icon?.art}
    </svg>
  );
}
