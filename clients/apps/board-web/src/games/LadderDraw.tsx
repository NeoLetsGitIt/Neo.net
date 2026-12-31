import { useEffect } from "react";
import { animals } from "../art";
import { sound } from "../sound";
import { t } from "../text";
import type { GameProps } from "../types";
import { Art, Btn, press, seatColor, useFrame } from "../ui";
import { DrawSetup, type DrawView, DrawWait, type Line, line, useDraft } from "./DrawSetup";
import { travel } from "./draw";

type Spot = [column: number, level: number];
interface View extends DrawView {
  levels: number;
  rideMs: number;
  prizes: string[];
  rungs: Spot[] | null;
  rides: { entry: number; at: number; path: Spot[] }[];
  /** 내가 출발시킬 수 있는 이름들. */
  mine: number[];
}

export function LadderDraw({ view, you, players, act, over }: GameProps<View>) {
  if (view.startedAt)
    return <Ladder view={view} you={you} players={players} act={act} over={over} />;
  if (view.leader !== you) return <DrawWait view={view} players={players} />;
  return <Setup view={view} players={players} act={act} />;
}

function Setup({ view, players, act }: Pick<GameProps<View>, "view" | "players" | "act">) {
  const [lines, setLines] = useDraft<Line[]>(
    "ladder",
    players,
    view.entries.map((n, i) => line(n, i === 0 ? t("common.win") : "")),
  );
  return (
    <DrawSetup
      lines={lines}
      limits={view.limits}
      onLines={setLines}
      prizes
      onStart={() =>
        act({
          type: "start",
          names: lines.map((l) => l.name.trim()),
          prizes: lines.map((l) => l.prize),
        })
      }
    />
  );
}

const W = 340;
const top = 74;
const H = 330;

function Ladder({ view, you, players, act, over }: Omit<GameProps<View>, "waiting">) {
  const latest = Math.max(0, ...view.rides.map((r) => r.at)) + view.rideMs;
  const now = useFrame(!over && view.rides.length > 0);
  const n = view.entries.length;
  const gap = W / n;
  const x = (column: number) => gap * (column + 0.5);
  const y = (level: number) => top + (H * (level + 1)) / (view.levels + 1);
  const size = Math.min(44, gap - 4);
  const me = view.entries.indexOf(players[you]?.name ?? "");
  const riding = view.rides.map((r) => {
    const done = over ? 1 : (now - r.at) / view.rideMs;
    return {
      ...r,
      done: done >= 1,
      trail: travel(
        r.path.map(([c, l]) => [x(c), y(l)]),
        done,
      ),
    };
  });
  const arrived = riding.filter((r) => r.done);
  useEffect(() => {
    if (arrived.length) sound("good");
  }, [arrived.length]);
  const mood = (e: number) => (arrived.some((r) => r.entry === e) ? "happy" : "idle");
  const label = Math.min(13, Math.max(8.5, gap / 3.6));
  const short = (text: string) => {
    const room = Math.max(3, Math.floor((gap - 4) / label));
    return text.length > room ? [text.slice(0, room), text.slice(room, room * 2)] : [text];
  };

  return (
    <div className="game ladder">
      <svg
        viewBox={`0 0 ${W} ${top + H + 62}`}
        className="ladder-board"
        role="img"
        aria-label={t("ladder_draw.ladder")}
      >
        {Array.from({ length: n }, (_, c) => (
          <g key={`pole-${c + 1}`} strokeLinecap="round">
            <path d={`M${x(c)} ${top}V${top + H}`} stroke="#a8652d" strokeWidth="9" />
            <path d={`M${x(c) - 1} ${top}V${top + H}`} stroke="#f0ae68" strokeWidth="5" />
          </g>
        ))}
        {view.rungs?.map(([level, c]) => (
          <g key={`${level}-${c}`} strokeLinecap="round">
            <path d={`M${x(c)} ${y(level)}H${x(c + 1)}`} stroke="#a8652d" strokeWidth="9" />
            <path d={`M${x(c)} ${y(level) - 1}H${x(c + 1)}`} stroke="#f0ae68" strokeWidth="5" />
          </g>
        ))}
        {!view.rungs && (
          <g className="ladder-cover">
            <rect x="4" y={top + 26} width={W - 8} height={H - 52} rx="34" fill="#ffffff" />
            {[0, 1, 2].map((i) => (
              <Art key={i} id="cloud" x={-14 + i * 112} y={top - 32} size={150} />
            ))}
            <Art id="cat-sleep" x={W / 2 - 45} y={top + H / 2 - 62} size={90} />
            <text x={W / 2} y={top + H / 2 + 56} className="ladder-text" fontSize="16">
              {t("ladder_draw.hint_clouds")}
            </text>
          </g>
        )}
        {riding.map((r) => (
          <polyline
            key={r.entry}
            points={r.trail.map((p) => p.join()).join(" ")}
            fill="none"
            stroke={seatColor(r.entry)}
            strokeWidth="5.5"
            strokeLinejoin="round"
            strokeLinecap="round"
            opacity="0.85"
          />
        ))}
        {view.prizes.map((prize, c) => {
          const taken = arrived.find((r) => r.path[r.path.length - 1]?.[0] === c);
          return (
            <g key={`prize-${c + 1}`}>
              <rect
                x={x(c) - gap / 2 + 2}
                y={top + H + 14}
                width={gap - 4}
                height="42"
                rx="11"
                fill={taken ? seatColor(taken.entry) : "#ffffff"}
                stroke={taken ? "#ffffff" : "#ecdff0"}
                strokeWidth="2.5"
              />
              {short(prize).map((part, i, all) => (
                <text
                  key={`${i + 1}`}
                  x={x(c)}
                  y={top + H + 35 + label * 0.36 + (i - (all.length - 1) / 2) * label * 1.15}
                  className="ladder-text"
                  fontSize={label}
                  fill={taken ? "#ffffff" : "#4a3350"}
                >
                  {part}
                </text>
              ))}
            </g>
          );
        })}
        {view.entries.map((name, e) => {
          const ride = riding.find((r) => r.entry === e);
          const can = view.mine.includes(e) && !over;
          const spot = ride?.trail[ride.trail.length - 1];
          return (
            <g key={name}>
              <text
                x={x(e)}
                y={12}
                className="ladder-text"
                fontSize={label}
                fill={e === me ? "#c4254a" : "#4a3350"}
              >
                {short(e === me ? t("common.me") : name)[0]}
              </text>
              <g
                {...press(
                  can ? () => void act({ type: "go", entry: e }) : null,
                  t("ladder_draw.ride", name),
                )}
                className={can ? "ladder-go" : ""}
              >
                <circle
                  cx={x(e)}
                  cy={42}
                  r={size / 2}
                  fill={ride ? "#f1e8f5" : "#ffffff"}
                  stroke={seatColor(e)}
                  strokeWidth="3"
                  opacity={ride ? 0.5 : 1}
                />
                {!ride && (
                  <Art
                    id={`${animals[e % animals.length]}-idle`}
                    x={x(e) - size * 0.44}
                    y={42 - size * 0.47}
                    size={size * 0.88}
                  />
                )}
              </g>
              {spot && (
                <g transform={`translate(${spot[0]} ${spot[1]})`}>
                  <circle r={size * 0.42} fill="#ffffff" stroke={seatColor(e)} strokeWidth="3" />
                  <Art
                    id={`${animals[e % animals.length]}-${mood(e)}`}
                    x={-size * 0.37}
                    y={-size * 0.39}
                    size={size * 0.74}
                  />
                </g>
              )}
            </g>
          );
        })}
      </svg>
      <div className="actions">
        {over || (view.rides.length === n && now < latest) || !view.mine.length ? (
          <p className="hint">{over ? t("ladder_draw.all_arrived") : t("ladder_draw.riding")}</p>
        ) : (
          <>
            {view.leader === you && (
              <Btn onClick={() => void act({ type: "go" })}>{t("ladder_draw.ride_all")}</Btn>
            )}
            <p className="hint">
              {view.leader === you
                ? t("ladder_draw.hint_tap_animal")
                : t("ladder_draw.hint_tap_mine")}
            </p>
          </>
        )}
      </div>
    </div>
  );
}
