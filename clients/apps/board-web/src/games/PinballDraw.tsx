import { useEffect, useRef } from "react";
import { animals } from "../art";
import { sound } from "../sound";
import { t as say } from "../text";
import type { GameProps } from "../types";
import { Art, Btn, seatColor, useFrame } from "../ui";
import { DrawSetup, type DrawView, DrawWait, type Line, line, useDraft } from "./DrawSetup";
import { ballAt, racedAt, standing } from "./draw";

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
  /** x, y, 반지름, 종류(0 핀 · 1 버섯 · 2 꿀단지). */
  pins: [number, number, number, number][];
  walls: [number, number, number, number][];
  /** x, y, 반 길이, 1초에 도는 각도. */
  spinners: [number, number, number, number][];
  /** x1, x2, y. doorAt 에 열린다. */
  door: [number, number, number];
  doorAt: number;
  /** 승부가 갈리는 순간의 느린 화면: 시작과 끝. */
  slow: [number, number];
  slowRate: number;
  /** 목록 번호, 1 로켓 · 0 꿀단지, 시작과 끝. */
  moments: [number, number, number, number][];
  /** 노리는 자리(선두 또는 꼴찌)의 주인이 바뀐 때와 새 주인. */
  changes: [number, number][];
  paths: number[][];
  arrivals: number[];
  order: number[];
}

/** 한 화면에 보이는 높이. */
const windowHeight = 128;
const pinArt = ["pin", "mushroom", "honey"];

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
      limits={view.limits}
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
            {last ? say("pinball_draw.last_wins") : say("pinball_draw.first_wins")}
          </label>
        ))}
      </div>
      <div className="stepper">
        <Btn
          kind="plain"
          label={say("pinball_draw.fewer")}
          disabled={count <= 1}
          onClick={() => setDraft({ ...draft, count: count - 1 })}
        >
          −
        </Btn>
        <b>{say("pinball_draw.count", count)}</b>
        <Btn
          kind="plain"
          label={say("pinball_draw.more")}
          disabled={count >= draft.lines.length - 1}
          onClick={() => setDraft({ ...draft, count: count + 1 })}
        >
          +
        </Btn>
      </div>
      <input
        value={draft.prize}
        maxLength={view.limits.text}
        placeholder={say("pinball_draw.prize_input")}
        aria-label={say("pinball_draw.prize")}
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
  const goal = Math.min(
    most,
    Math.max(0, cameraTarget(view, t) - windowHeight * (view.first ? 0.62 : 0.3)),
  );
  const passed = Math.min(0.1, Math.max(0, (now - camera.current.at) / 1000));
  camera.current = over
    ? { y: most, at: now }
    : { y: camera.current.y + (goal - camera.current.y) * Math.min(1, passed * 7), at: now };
  const top = camera.current.y;

  const landed = view.order.filter((e) => (view.arrivals[e] ?? 0) <= t);
  const hit = (rank: number) =>
    view.first ? rank < view.count : rank >= view.order.length - view.count;
  const lastHit = landed.length > 0 && hit(landed.length - 1);
  useEffect(() => {
    if (landed.length) sound(lastHit ? "ding" : "pop");
  }, [landed.length, lastHit]);
  const ranks = standing(view.paths, view.arrivals, t, view.frameMs);
  const change = view.changes.filter(([at]) => at <= t).at(-1);
  const fresh = !over && change && t - change[0] < 1000 ? change : undefined;
  useEffect(() => {
    if (change && !over) sound("turn");
  }, [change, over]);
  const slow = !over && t >= view.slow[0] && t < view.slow[1];
  const opening = Math.min(1, Math.max(0, (t - view.doorAt) / 250));
  const count = Math.ceil(-t / 1000);
  useEffect(() => {
    if (count > 0) sound("tap");
  }, [count]);

  const mine = view.entries.indexOf(players[you]?.name ?? "");
  const seen = (y: number, r: number) => y + r > top && y - r < top + windowHeight;
  return (
    <div className="game pinball">
      <p className="draw-goal">
        {say(
          "pinball_draw.result_prefix",
          view.first ? say("pinball_draw.first_in") : say("pinball_draw.last_in"),
          view.count,
        )}
        <b>{view.prize}</b>
      </p>
      <div className={`pinball-frame ${slow ? "slow" : ""}`}>
        <svg
          viewBox={`0 ${top} ${view.width} ${windowHeight}`}
          role="img"
          aria-label={say("pinball_draw.board")}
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
                id={pinArt[big] ?? "pin"}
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
                transform={`translate(${x} ${y}) rotate(${((over ? 0 : Math.max(0, racedAt(t, view.slow, view.slowRate))) / 1000) * turn})`}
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
          {[
            [view.door[0], 1],
            [view.door[1], -1],
          ].map(([x = 0, side = 1]) => (
            <g
              key={side}
              transform={`translate(${x} ${view.door[2]}) rotate(${opening * 85 * side}) scale(${side} 1)`}
              strokeLinecap="round"
            >
              <path
                d={`M0 0H${(view.door[1] - view.door[0]) / 2 - 1}`}
                stroke="#b3263f"
                strokeWidth="3"
              />
              <path
                d={`M0 -0.4H${(view.door[1] - view.door[0]) / 2 - 1}`}
                stroke="#ff6f86"
                strokeWidth="1.6"
              />
            </g>
          ))}
          {view.entries.map((name, e) => {
            const [x, y] = ballAt(view.paths[e] ?? [], t, view.frameMs);
            if (!seen(y, 6) || landed.includes(e)) return null;
            const r = view.ball;
            const flying = view.moments.some(
              ([who, rocket, from, to]) => rocket && who === e && t >= from && t < to + 120,
            );
            return (
              <g key={name}>
                {flying && (
                  <g transform={`translate(${x} ${y - r})`}>
                    <path
                      d={`M-3.2 1Q-3 -8 0 ${-15 - (now % 90) / 20}Q3 -8 3.2 1Z`}
                      fill="#ff7a2f"
                    />
                    <path d="M-1.8 1Q-1.6 -5 0 -9Q1.6 -5 1.8 1Z" fill="#ffe14d" />
                  </g>
                )}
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
                  y={flying ? y + r + 4 : y - r - 1}
                  className="pinball-name"
                  fill={seatColor(e)}
                >
                  {e === mine ? say("common.me") : name}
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
        {fresh ? (
          <p className="pinball-news" key={fresh[0]}>
            <Art id={`${animals[fresh[1] % animals.length]}-${view.first ? "happy" : "sad"}`} />
            {fresh[1] === mine ? say("common.me") : view.entries[fresh[1]]}{" "}
            {view.first ? say("pinball_draw.leading") : say("pinball_draw.trailing")}
          </p>
        ) : (
          slow && <p className="pinball-news">{say("pinball_draw.decisive")}</p>
        )}
      </div>
      <ol
        className="arrivals"
        style={{ height: `${Math.ceil(ranks.length / 5) * 73}px` }}
        aria-label={say("pinball_draw.ranking")}
      >
        {view.entries.map((name, e) => {
          const rank = ranks.indexOf(e);
          const there = landed.includes(e);
          return (
            <li
              key={name}
              className={`${there ? "there" : ""} ${hit(rank) ? (there ? "hit" : "goal") : ""}`}
              style={{ left: `${(rank % 5) * 20}%`, top: `${Math.floor(rank / 5) * 73}px` }}
            >
              <b>{rank + 1}</b>
              <Art id={`${animals[e % animals.length]}-${there && hit(rank) ? "happy" : "idle"}`} />
              <span>{e === mine ? say("common.me") : name}</span>
            </li>
          );
        })}
      </ol>
    </div>
  );
}
