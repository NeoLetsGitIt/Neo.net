import { useCallback, useEffect } from "react";
import { sound } from "../sound";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, hasKeyboard, useFrame, useSpace } from "../ui";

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

/** 과일마다 다른 카드 바탕색. */
const backs = ["#ffe3e6", "#fff4c2", "#ece0ff", "#e6f7c8"];

function FruitCard({ card }: { card: number }) {
  const size = card % 10 === 1 ? 44 : card % 10 < 4 ? 28 : 25;
  return (
    <svg className="fruit-card" viewBox="0 0 60 90" aria-hidden="true">
      <rect y="3" width="60" height="87" rx="11" fill="#e8cfae" />
      <rect width="60" height="87" rx="11" fill="#fffdf6" />
      <rect x="3" y="3" width="54" height="81" rx="8.5" fill={backs[Math.floor(card / 10)]} />
      {spots[card % 10]?.map(([x, y]) => (
        <Art
          key={`${x}-${y}`}
          id={`fruit-${Math.floor(card / 10)}`}
          x={x - size / 2}
          y={y - 1.5 - size / 2}
          size={size}
        />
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
  const rung = view.lastRinger >= 0;
  useEffect(() => {
    if (!rung || !view.rings) return;
    sound("ding");
    const later = setTimeout(() => sound(view.lastRight ? "good" : "bad"), 260);
    return () => clearTimeout(later);
  }, [rung, view.rings, view.lastRight]);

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
              <span className="who">
                <Avatar
                  seat={i}
                  mood={
                    view.out[i]
                      ? "sleep"
                      : view.lastRinger === i
                        ? view.lastRight
                          ? "happy"
                          : "sad"
                        : "idle"
                  }
                />
                <b>{i === you ? t("common.me") : p.name}</b>
              </span>
              {typeof top === "number" ? (
                <div key={`${top}-${view.piles[i]}`} className="flip-in">
                  <FruitCard card={top} />
                </div>
              ) : (
                <div className="fruit-card none" />
              )}
              <small>
                {t(
                  "fruit_bell.player_line",
                  view.out[i] ? t("fruit_bell.out") : t("common.pile", view.decks[i]),
                  view.piles[i],
                )}
              </small>
            </div>
          );
        })}
      </div>
      {view.lastRinger >= 0 && (
        <p className={`ring-result ${view.lastRight ? "right" : "wrong"}`} key={view.rings}>
          {players[view.lastRinger]?.name}:{" "}
          {view.lastRight
            ? t("fruit_bell.right_mark", view.lastCards)
            : t("fruit_bell.wrong_mark", view.lastCards)}
        </p>
      )}
      <div className="bell-row">
        <Btn disabled={!ready} onClick={() => void act({ type: "flip" })}>
          {t("fruit_bell.flip")}
        </Btn>
        <button
          type="button"
          className="bell"
          disabled={!alive}
          onPointerDown={ring}
          aria-label={t("fruit_bell.ring")}
        >
          <Art
            key={view.rings}
            id={view.lastRight || !view.rings ? "bell-happy" : "bell-idle"}
            className={view.rings ? "rung" : ""}
          />
          {t("fruit_bell.bell_shout")}
        </button>
      </div>
      <p className="hint">
        {over
          ? ""
          : mine
            ? t("fruit_bell.hint_flip")
            : t("fruit_bell.hint_ring", hasKeyboard ? t("fruit_bell.space_key") : "")}
      </p>
    </div>
  );
}
