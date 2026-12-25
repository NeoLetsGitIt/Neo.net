import { useEffect, useRef } from "react";
import { animals } from "../art";
import { sound } from "../sound";
import type { GameProps } from "../types";
import { Art, Btn, seatColor, useFrame } from "../ui";
import { DrawSetup, type DrawView, DrawWait, type Line, line, useDraft } from "./DrawSetup";
import { ballAt } from "./draw";

/** 자리 단위는 판 너비의 1/100. paths 는 frameMs 마다의 x, y (0.1 단위). */
interface View extends DrawView {
  first: boolean;
  count: number;
  prize: string;
  dropAt: number;
  frameMs: number;
  width: number;
  height: number;
  ball: number;
  /** x, y, 반지름, 1 이면 버섯. */
  pins: [number, number, number, number][];
  walls: [number, number, number, number][];
  /** x, y, 반 길이, 1초에 도는 각도. */
  spinners: [number, number, number, number][];
  paths: number[][];
  arrivals: number[];
  order: number[];
}

/** 한 화면에 보이는 높이. */
const windowHeight = 128;

/** 화면이 따라갈 공: 아직 승부가 남은 자리(뽑히는 마지막 순위)의 앞쪽. */
function cameraTarget(view: View, t: number) {
  const running = view.order.filter((e) => (view.arrivals[e] ?? 0) > t);
  const depth = (e: number) => ballAt(view.paths[e] ?? [], t, view.frameMs)[1];
  const depths = running.map(depth).sort((a, b) => b - a);
  if (!depths.length) return view.height;
  if (!view.first) return depths[depths.length - 1] ?? 0;
  return depths[0] ?? 0;
}

export function PinballDraw({ view, you, players, act, over }: GameProps<View>) {
  if (view.startedAt)
    return <Course key={view.startedAt} view={view} you={you} players={players} over={over} />;
  if (view.leader !== you) return <DrawWait view={view} players={players} />;
  return <Setup view={view} players={players} act={act} />;
}

function Setup({ view, players, act }: Pick<GameProps<View>, "view" | "players" | "act">) {
  const [draft, setDraft] = useDraft("pinball", players, {
    lines: view.entries.map((n) => line(n)) as Line[],
    last: false,
    count: 1,
    prize: "",
  });
  const count = Math.min(draft.count, draft.lines.length - 1);
  return (
    <DrawSetup
      lines={draft.lines}
      onLines={(lines) => setDraft({ ...draft, lines })}
      onStart={() =>
        act({
          type: "start",
          names: draft.lines.map((l) => l.name.trim()),
          last: draft.last,
          count,
          prize: draft.prize,
        })
      }
    >
      <div className="segments">
        {[false, true].map((last) => (
          <label key={String(last)} className={draft.last === last ? "on" : ""}>
            <input
              type="radio"
              name="last"
              checked={draft.last === last}
              onChange={() => setDraft({ ...draft, last })}
            />
            {last ? "꼴찌가 뽑힘" : "먼저 온 공이 뽑힘"}
          </label>
        ))}
      </div>
      <div className="stepper">
        <Btn
          kind="plain"
          label="뽑을 수 줄이기"
          disabled={count <= 1}
          onClick={() => setDraft({ ...draft, count: count - 1 })}
        >
          −
        </Btn>
        <b>{count}명 뽑기</b>
        <Btn
          kind="plain"
          label="뽑을 수 늘리기"
          disabled={count >= draft.lines.length - 1}
          onClick={() => setDraft({ ...draft, count: count + 1 })}
        >
          +
        </Btn>
      </div>
      <input
        value={draft.prize}
        maxLength={20}
        placeholder="상품이나 벌칙 (비우면 “당첨”)"
        aria-label="상품이나 벌칙"
        onChange={(e) => setDraft({ ...draft, prize: e.target.value })}
      />
    </DrawSetup>
  );
}

function Course({ view, you, players, over }: Omit<GameProps<View>, "act" | "waiting">) {
  const now = useFrame(!over);
  const t = over ? Number.MAX_SAFE_INTEGER : now - view.dropAt;
  const camera = useRef({ y: 0, at: now });
  const most = view.height + 6 - windowHeight;
  const goal = Math.min(most, Math.max(0, cameraTarget(view, t) - windowHeight * 0.5));
  const passed = Math.min(0.1, Math.max(0, (now - camera.current.at) / 1000));
  camera.current = over
    ? { y: most, at: now }
    : { y: camera.current.y + (goal - camera.current.y) * Math.min(1, passed * 4), at: now };
  const top = camera.current.y;

  const landed = view.order.filter((e) => (view.arrivals[e] ?? 0) <= t);
  const hit = (rank: number) =>
    view.first ? rank < view.count : rank >= view.order.length - view.count;
  const lastHit = landed.length > 0 && hit(landed.length - 1);
  useEffect(() => {
    if (landed.length) sound(lastHit ? "ding" : "pop");
  }, [landed.length, lastHit]);
  const count = Math.ceil(-t / 1000);
  useEffect(() => {
    if (count > 0) sound("tap");
  }, [count]);

  const mine = view.entries.indexOf(players[you]?.name ?? "");
  const seen = (y: number, r: number) => y + r > top && y - r < top + windowHeight;
  return (
    <div className="game pinball">
      <p className="draw-goal">
        {view.first ? "먼저 들어온" : "늦게 들어온"} {view.count}명: <b>{view.prize}</b>
      </p>
      <div className="pinball-frame">
        <svg
          viewBox={`0 ${top} ${view.width} ${windowHeight}`}
          role="img"
          aria-label="핀볼판"
          className="pinball-board"
        >
          <rect width={view.width} height={view.height + 10} fill="#fff4fa" />
          {Array.from({ length: Math.ceil(view.height / 24) }, (_, i) => (
            <rect key={`band-${i * 24}`} y={i * 24} width={view.width} height="12" fill="#ffe6f3" />
          ))}
          {Array.from({ length: 20 }, (_, i) => (
            <rect
              key={`finish-${i + 1}`}
              x={(i % 10) * 10 + (i < 10 ? 0 : 5)}
              y={view.height + (i < 10 ? 0 : 3)}
              width="5"
              height="3"
              fill="#4a3350"
            />
          ))}
          {view.walls.map(([x1, y1, x2, y2]) => (
            <g key={`${x1}-${y1}`} strokeLinecap="round">
              <path d={`M${x1} ${y1 + 0.9}L${x2} ${y2 + 0.9}`} stroke="#a8652d" strokeWidth="2.6" />
              <path d={`M${x1} ${y1}L${x2} ${y2}`} stroke="#f0ae68" strokeWidth="2" />
            </g>
          ))}
          {view.pins
            .filter(([, y, r]) => seen(y, r))
            .map(([x, y, r, big]) => (
              <Art
                key={`${x}-${y}`}
                id={big ? "mushroom" : "pin"}
                x={x - r * 1.08}
                y={y - r * 1.08}
                size={r * 2.16}
              />
            ))}
          {view.spinners
            .filter(([, y, r]) => seen(y, r))
            .map(([x, y, r, turn]) => (
              <g
                key={`${x}-${y}`}
                transform={`translate(${x} ${y}) rotate(${((over ? 0 : Math.max(0, t)) / 1000) * turn})`}
              >
                <rect
                  x={-r - 1.1}
                  y="-1.1"
                  width={r * 2 + 2.2}
                  height="2.2"
                  rx="1.1"
                  fill="#7a5ad1"
                />
                <rect x={-r} y="-0.8" width={r * 2} height="0.7" rx="0.35" fill="#b9a2f2" />
                <circle r="2" fill="#ffc02e" stroke="#ffffff" strokeWidth="0.6" />
              </g>
            ))}
          {view.entries.map((name, e) => {
            const [x, y] = ballAt(view.paths[e] ?? [], t, view.frameMs);
            if (!seen(y, 6) || landed.includes(e)) return null;
            const r = view.ball;
            return (
              <g key={name}>
                <circle
                  cx={x}
                  cy={y}
                  r={r}
                  fill="#ffffff"
                  stroke={seatColor(e)}
                  strokeWidth="0.7"
                />
                <Art
                  id={`${animals[e % animals.length]}-${e === mine ? "happy" : "idle"}`}
                  x={x - r * 0.88}
                  y={y - r * 0.94}
                  size={r * 1.76}
                />
                <text
                  x={Math.min(92, Math.max(8, x))}
                  y={y - r - 1}
                  className="pinball-name"
                  fill={seatColor(e)}
                >
                  {e === mine ? "나" : name}
                </text>
              </g>
            );
          })}
        </svg>
        {count > 0 && (
          <div className="pinball-count" key={count}>
            {count}
          </div>
        )}
      </div>
      <ol className="arrivals">
        {view.order.map((e, rank) => {
          const there = landed.includes(e);
          return (
            <li
              key={e}
              className={`${there ? "there" : ""} ${there && hit(rank) ? "hit" : ""} ${hit(rank) ? "goal" : ""}`}
            >
              {there ? (
                <>
                  <Art id={`${animals[e % animals.length]}-${hit(rank) ? "happy" : "idle"}`} />
                  <span>{e === mine ? "나" : view.entries[e]}</span>
                </>
              ) : (
                <b>{rank + 1}</b>
              )}
            </li>
          );
        })}
      </ol>
    </div>
  );
}
