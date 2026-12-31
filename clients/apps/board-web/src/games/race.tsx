import { useEffect, useState } from "react";
import { serverNow } from "../session";
import { t } from "../text";
import type { RoomPlayer } from "../types";
import { Btn } from "../ui";

/** 난이도를 고르고 혼자 풀거나 겨루는 퍼즐(스도쿠 · 주차장 탈출)이 함께 쓰는 것. */
export const levels = [t("race.easy"), t("race.normal"), t("race.hard")];

/** 0.5초마다 다시 그린다 (걸린 시간 · 쉬는 시간). */
export function useClock(active: boolean) {
  const [now, setNow] = useState(serverNow);
  useEffect(() => {
    if (!active) return;
    const timer = setInterval(() => setNow(serverNow()), 500);
    return () => clearInterval(timer);
  }, [active]);
  return now;
}

export function Elapsed({ now, from }: { now: number; from: number }) {
  const seconds = Math.max(0, Math.floor((now - from) / 1000));
  return (
    <span className="plain-chip">
      {Math.floor(seconds / 60)}:{String(seconds % 60).padStart(2, "0")}
    </span>
  );
}

/** 맨 앞사람이 난이도를 고른다. about 은 난이도마다 한 줄. */
export function LevelPick(props: {
  leader: number;
  you: number;
  players: RoomPlayer[];
  about: string[];
  act: (action: Record<string, unknown>) => Promise<boolean>;
}) {
  const mine = props.leader === props.you;
  return (
    <>
      <p className="hint">
        {mine ? t("race.hint_level") : t("race.level_waiting", props.players[props.leader]?.name)}
      </p>
      {mine && (
        <div className="actions level-pick">
          {levels.map((name, level) => (
            <Btn key={name} onClick={() => void props.act({ type: "level", level })}>
              {name} <small>{props.about[level]}</small>
            </Btn>
          ))}
        </div>
      )}
    </>
  );
}
