import { useCallback } from "react";
import type { GameProps } from "../types";
import { Btn, hasKeyboard, seatColor, useFrame, useSpace } from "../ui";

interface View {
  tops: (number | null)[];
  piles: number[];
  decks: number[];
  out: boolean[];
  turn: number;
  lastRinger: number;
  lastRight: boolean;
  lastCards: number;
  rings: number;
  flipReadyAt: number;
}

/** 직접 그린 과일 넷: 딸기 · 바나나 · 자두 · 라임. */
const fruits = [
  <g key="strawberry">
    <path d="M0 9 C-11 2 -9 -8 0 -6 C9 -8 11 2 0 9 Z" fill="#d93a45" />
    <path d="M-5 -7 L0 -4 L5 -7 L2 -10 L0 -8 L-2 -10 Z" fill="#3f9b4b" />
    <path d="M-3 -1 v1 M3 -1 v1 M0 3 v1" stroke="#ffe08a" strokeWidth="1.3" />
  </g>,
  <g key="banana">
    <path
      d="M-9 -5 C-7 6 3 10 10 3 C5 4 -2 2 -5 -7 Z"
      fill="#f2c230"
      stroke="#b88a10"
      strokeWidth="0.8"
    />
    <path d="M-9 -5 L-7.500 -9 L-5 -7 Z" fill="#7a5a18" />
  </g>,
  <g key="plum">
    <circle r="8" cy="1" fill="#7446b0" />
    <path d="M0 -6 C2 -2 2 4 0 8" stroke="#55308a" strokeWidth="1.2" fill="none" />
    <path d="M0 -7 C2 -12 7 -11 8 -9 C5 -7 2 -6 0 -7 Z" fill="#3f9b4b" />
  </g>,
  <g key="lime">
    <circle r="8.500" fill="#5fae3a" />
    <circle r="6.500" fill="#d9f0b4" />
    <path d="M0 -6 V6 M-5.500 -3 L5.500 3 M-5.500 3 L5.500 -3" stroke="#5fae3a" strokeWidth="1.3" />
  </g>,
];

const spots: Record<number, [number, number][]> = {
  1: [[30, 45]],
  2: [
    [30, 26],
    [30, 64],
  ],
  3: [
    [30, 20],
    [30, 45],
    [30, 70],
  ],
  4: [
    [18, 26],
    [42, 26],
    [18, 64],
    [42, 64],
  ],
  5: [
    [17, 22],
    [43, 22],
    [30, 45],
    [17, 68],
    [43, 68],
  ],
};

function FruitCard({ card }: { card: number }) {
  return (
    <svg className="fruit-card" viewBox="0 0 60 90" aria-hidden="true">
      <rect x="1" y="1" width="58" height="88" rx="8" fill="#fffdf6" stroke="#0003" />
      {spots[card % 10]?.map(([x, y]) => (
        <g key={`${x}-${y}`} transform={`translate(${x} ${y}) scale(1.150)`}>
          {fruits[Math.floor(card / 10)]}
        </g>
      ))}
    </svg>
  );
}

export function FruitBell({ view, you, players, act, over }: GameProps<View>) {
  const now = useFrame(!over && view.turn === you);
  const alive = !over && !view.out[you];
  const mine = view.turn === you && alive;
  // 앞 카드가 뒤집힌 직후에는 서버가 받지 않는다 — 그때까지 단추를 잠가 둔다
  const ready = mine && now >= view.flipReadyAt;
  const ring = useCallback(() => void act({ type: "ring" }), [act]);
  useSpace(ring, alive);

  return (
    <div className="game fruit-bell">
      <div className="fruit-seats">
        {players.map((p, i) => {
          const top = view.tops[i];
          return (
            <div
              key={p.userId}
              className={`fruit-seat ${view.turn === i && !over ? "now" : ""} ${view.out[i] ? "out" : ""}`}
            >
              <b style={{ color: seatColor(i) }}>
                {p.name}
                {i === you ? " (나)" : ""}
              </b>
              {typeof top === "number" ? (
                <div key={`${top}-${view.piles[i]}`} className="flip-in">
                  <FruitCard card={top} />
                </div>
              ) : (
                <div className="fruit-card none" />
              )}
              <small>
                {view.out[i] ? "탈락" : `더미 ${view.decks[i]}장`} · 앞 {view.piles[i]}장
              </small>
            </div>
          );
        })}
      </div>
      {view.lastRinger >= 0 && (
        <p className={`ring-result ${view.lastRight ? "right" : "wrong"}`} key={view.rings}>
          {players[view.lastRinger]?.name}:{" "}
          {view.lastRight ? `정답! ${view.lastCards}장 획득` : `땡! 벌칙 ${view.lastCards}장`}
        </p>
      )}
      <div className="bell-row">
        <Btn disabled={!ready} onClick={() => void act({ type: "flip" })}>
          카드 뒤집기
        </Btn>
        <button
          type="button"
          className="bell"
          disabled={!alive}
          onPointerDown={ring}
          aria-label="종 치기"
        >
          <svg viewBox="0 0 100 80" aria-hidden="true">
            <path d="M12 62 a38 38 0 0 1 76 0 z" fill="#f0b92f" stroke="#a87b12" strokeWidth="2" />
            <path d="M24 56 a28 28 0 0 1 18 -24" stroke="#fff9" strokeWidth="5" fill="none" />
            <rect x="6" y="62" width="88" height="11" rx="5" fill="#7a5a18" />
            <circle cx="50" cy="20" r="7" fill="#7a5a18" />
          </svg>
          종!
        </button>
      </div>
      <p className="hint">
        {over
          ? ""
          : mine
            ? "내 차례: 카드를 뒤집으세요"
            : `같은 과일이 정확히 5개면 종을 치세요${hasKeyboard ? " (스페이스바)" : ""}`}
      </p>
    </div>
  );
}
