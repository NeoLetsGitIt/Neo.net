import { type PointerEvent, useEffect, useRef, useState } from "react";
import { sound } from "../sound";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, Avatar, Btn, seatColor } from "../ui";
import { type Car, readCars } from "./cars";
import { Elapsed, LevelPick, levels, useClock } from "./race";

interface View {
  level: number;
  leader: number;
  board: string;
  stage: number[];
  stages: number;
  best: number;
  moves: number;
  total: number[];
  undo: boolean;
  hints: number;
  startedAt: number;
  ending: string | null;
}

const about = [
  t("parking_escape.level_easy"),
  t("parking_escape.level_normal"),
  t("parking_escape.level_hard"),
];

export function ParkingEscape({ view, you, players, act, over }: GameProps<View>) {
  const [drag, setDrag] = useState<{ car: number; by: number } | null>(null);
  const [sent, setSent] = useState<{ car: number; by: number; board: string } | null>(null);
  const from = useRef(0);
  const svg = useRef<SVGSVGElement>(null);
  const playing = view.level >= 0 && !over;
  const now = useClock(playing);
  const stage = view.stage[you] ?? 0;
  useEffect(() => {
    if (stage > 0) sound("good");
  }, [stage]);

  if (view.level < 0) {
    return (
      <div className="game parking">
        <LevelPick leader={view.leader} you={you} players={players} about={about} act={act} />
      </div>
    );
  }

  const cars = readCars(view.board);
  /** 손가락 자리 (판의 좌표, 차가 움직이는 방향). */
  const along = (e: PointerEvent, car: Car) => {
    const box = svg.current?.getBoundingClientRect();
    if (!box) return 0;
    return car.across
      ? ((e.clientX - box.left) / box.width) * 680
      : ((e.clientY - box.top) / box.height) * 640;
  };
  const down = (e: PointerEvent<SVGGElement>, i: number, car: Car) => {
    if (!playing) return;
    e.currentTarget.setPointerCapture(e.pointerId);
    from.current = along(e, car);
    setDrag({ car: i, by: 0 });
  };
  const move = (e: PointerEvent, i: number, car: Car) => {
    if (drag?.car !== i) return;
    const by = (along(e, car) - from.current) / 100;
    setDrag({ car: i, by: Math.max(-car.back, Math.min(car.ahead, by)) });
  };
  const slide = (i: number, by: number) => {
    // 답이 올 때까지 옮긴 자리에 둔다
    setSent({ car: i, by, board: view.board });
    void act({ type: "move", car: i, by }).then((ok) => ok || setSent(null));
  };
  const up = (i: number, car: Car) => {
    if (drag?.car !== i) return;
    const by = Math.round(drag.by);
    // 살짝 누르기만 했으면 한쪽으로만 갈 수 있을 때 끝까지 민다
    if (by !== 0) slide(i, by);
    else if (Math.abs(drag.by) < 0.1 && (car.back === 0) !== (car.ahead === 0))
      slide(i, car.ahead || -car.back);
    setDrag(null);
  };

  return (
    <div className="game parking">
      <div className="status-line">
        <span className="plain-chip">{levels[view.level]}</span>
        {!over && <Elapsed now={now} from={view.startedAt} />}
        {players.map((p, i) => (
          <span key={p.userId}>
            <Avatar seat={i} mood={view.stage[i] === view.stages ? "happy" : "idle"} />
            <b>
              {view.stage[i]}/{view.stages}
            </b>
          </span>
        ))}
      </div>
      {!over && (
        <p className="parking-count">
          {t("parking_escape.stage_prefix", stage + 1)}
          <b>{view.moves}</b>
          {t("parking_escape.moves_prefix")}
          <small>{t("parking_escape.best", view.best)}</small>
        </p>
      )}
      <svg
        ref={svg}
        viewBox="-20 -20 680 640"
        className="parking-lot"
        role="img"
        aria-label={t("parking_escape.lot")}
      >
        <rect x="-20" y="-20" width="640" height="640" rx="30" fill="#5d6b8c" />
        <rect x="-4" y="-4" width="608" height="608" rx="16" fill="#8b9abd" />
        <rect x="596" y="200" width="64" height="100" fill="#8b9abd" />
        <path
          d="M618 226 L642 250 L618 274"
          fill="none"
          stroke="#fff3a8"
          strokeWidth="12"
          strokeLinecap="round"
          strokeLinejoin="round"
        />
        {Array.from({ length: 36 }, (_, i) => (
          <rect
            key={i}
            x={(i % 6) * 100 + 5}
            y={Math.floor(i / 6) * 100 + 5}
            width="90"
            height="90"
            rx="14"
            fill={Math.floor(i / 6) === 2 ? "#a9b7d6" : "#9aa8c9"}
          />
        ))}
        {cars.map((car, i) => {
          const shift =
            drag?.car === i ? drag.by : sent?.car === i && sent.board === view.board ? sent.by : 0;
          const x = (car.at % 6) * 100 + (car.across ? shift * 100 : 0);
          const y = Math.floor(car.at / 6) * 100 + (car.across ? 0 : shift * 100);
          return (
            // biome-ignore lint/a11y/useSemanticElements: SVG 안의 차라 button 을 쓸 수 없다
            <g
              key={`${stage}-${i}`}
              role="button"
              tabIndex={playing ? 0 : -1}
              aria-label={t(
                "parking_escape.car_label",
                i === 0 ? t("parking_escape.my_car") : t("parking_escape.nth_car", i),
                car.across ? t("parking_escape.across") : t("parking_escape.down"),
                car.length,
              )}
              className={`car ${drag?.car === i ? "held" : ""}`}
              style={{ transform: `translate(${x}px, ${y}px)` }}
              onPointerDown={(e) => down(e, i, car)}
              onPointerMove={(e) => move(e, i, car)}
              onPointerUp={() => up(i, car)}
              onPointerCancel={() => setDrag(null)}
              onKeyDown={(e) => {
                const by = car.across
                  ? { ArrowLeft: -1, ArrowRight: 1 }[e.key]
                  : { ArrowUp: -1, ArrowDown: 1 }[e.key];
                if (!by || !playing) return;
                e.preventDefault();
                if (by < 0 ? car.back : car.ahead) slide(i, by);
              }}
            >
              <rect
                width={car.across ? car.length * 100 : 100}
                height={car.across ? 100 : car.length * 100}
                fill="transparent"
              />
              <g transform={car.across ? undefined : "translate(100 0) rotate(90)"}>
                <CarArt car={i} length={car.length} />
              </g>
            </g>
          );
        })}
      </svg>
      <p className="hint">{over ? (view.ending ?? "") : t("parking_escape.hint_goal")}</p>
      {!over && (
        <div className="actions">
          <Btn kind="plain" disabled={!view.undo} onClick={() => void act({ type: "undo" })}>
            {t("parking_escape.undo")}
          </Btn>
          <Btn kind="plain" disabled={view.moves === 0} onClick={() => void act({ type: "reset" })}>
            {t("parking_escape.reset")}
          </Btn>
          {players.length === 1 && (
            <Btn kind="plain" onClick={() => void act({ type: "hint" })}>
              {t("parking_escape.hint_with", view.hints > 0 ? ` ${view.hints}` : "")}
            </Btn>
          )}
        </div>
      )}
    </div>
  );
}

/** 차마다 다른 색. 빨강은 내 차만 쓴다. */
const CarArt = ({ car, length }: { car: number; length: number }) => (
  <svg width={length * 100} height="100" overflow="visible" aria-hidden="true">
    <Art
      id={car === 0 ? "car-me" : `car-${length}`}
      size="100%"
      color={car === 0 ? undefined : seatColor(1 + ((car - 1) % 9))}
    />
  </svg>
);
