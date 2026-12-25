import { type ComponentType, useState } from "react";
import { GameIcon } from "./GameIcon";
import { BugChase } from "./games/BugChase";
import { CastleRoads } from "./games/CastleRoads";
import { ColorCards } from "./games/ColorCards";
import { DiceCasino } from "./games/DiceCasino";
import { FruitBell } from "./games/FruitBell";
import { GemMerchant } from "./games/GemMerchant";
import { PlaneSpin } from "./games/PlaneSpin";
import { SecretCode } from "./games/SecretCode";
import { TileRummy } from "./games/TileRummy";
import { WildShootout } from "./games/WildShootout";
import { rules } from "./rules";
import { act, roomCommand } from "./session";
import type { GameProps, Play, Room } from "./types";
import { Btn, Countdown, Modal, seatColor } from "./ui";

// biome-ignore lint/suspicious/noExplicitAny: 게임마다 view 모양이 다르다 — 각 화면이 자기 모양을 안다
const screens: Record<string, ComponentType<GameProps<any>>> = {
  "tile-rummy": TileRummy,
  "fruit-bell": FruitBell,
  "gem-merchant": GemMerchant,
  "secret-code": SecretCode,
  "color-cards": ColorCards,
  "plane-spin": PlaneSpin,
  "bug-chase": BugChase,
  "dice-casino": DiceCasino,
  "wild-shootout": WildShootout,
  "castle-roads": CastleRoads,
};

export function RoomScreen({ room }: { room: Room }) {
  const [showRules, setShowRules] = useState(false);
  const [leaving, setLeaving] = useState(false);
  const [hideResult, setHideResult] = useState<number | null>(null);
  const play = room.status === "waiting" ? null : room.play;
  const Screen = screens[room.game.id];
  const leave = () => (room.status === "playing" ? setLeaving(true) : void roomCommand("leave"));

  return (
    <main className="room">
      <header className="top">
        <div className="room-title">
          <b>{room.title}</b>
          <small>{room.game.name}</small>
        </div>
        <Btn kind="plain" onClick={() => setShowRules(true)}>
          규칙
        </Btn>
        <Btn kind="plain" onClick={leave}>
          나가기
        </Btn>
      </header>

      {!play && <WaitingRoom room={room} />}
      {play && (
        <>
          <TurnBar room={room} play={play} />
          <div className="table">
            {Screen && (
              <Screen
                view={play.view}
                you={room.you}
                players={room.players}
                waiting={play.waiting}
                over={play.result !== null}
                act={act}
              />
            )}
          </div>
          <GameLog log={play.log} />
        </>
      )}

      {play?.result && hideResult !== room.seq && (
        <ResultModal room={room} play={play} onHide={() => setHideResult(room.seq)} />
      )}
      {play?.result && hideResult === room.seq && (
        <div className="floating">
          <Btn onClick={() => setHideResult(null)}>결과 보기</Btn>
        </div>
      )}
      {showRules && (
        <Modal title={room.game.name} onClose={() => setShowRules(false)}>
          <ul className="rules">
            {rules[room.game.id]?.map((r) => (
              <li key={r}>{r}</li>
            ))}
          </ul>
        </Modal>
      )}
      {leaving && (
        <Modal title="게임에서 나갈까요?" onClose={() => setLeaving(false)}>
          <p>남은 게임은 컴퓨터가 대신 두고, 이 판으로 다시 돌아올 수 없습니다.</p>
          <div className="row">
            <Btn kind="danger" onClick={() => void roomCommand("leave")}>
              나가기
            </Btn>
            <Btn kind="plain" onClick={() => setLeaving(false)}>
              계속하기
            </Btn>
          </div>
        </Modal>
      )}
    </main>
  );
}

function TurnBar({ room, play }: { room: Room; play: Play }) {
  const mine = play.waiting.includes(room.you);
  return (
    <div className={`turnbar ${mine && !room.game.realTime ? "mine" : ""}`}>
      <div className="seats">
        {room.players.map((p, i) => (
          <span
            key={p.userId}
            className={`seat ${play.waiting.includes(i) ? "now" : ""} ${p.away ? "away" : ""}`}
            style={{ "--seat": seatColor(i) } as React.CSSProperties}
          >
            {p.name}
            {i === room.you ? " (나)" : ""}
            {p.away ? " 💤" : ""}
          </span>
        ))}
      </div>
      <Countdown deadline={play.deadline} />
    </div>
  );
}

function GameLog({ log }: { log: string[] }) {
  return (
    <details className="log">
      <summary>{log[log.length - 1] ?? "기록"}</summary>
      <ol>
        {[...log].reverse().map((line, i) => (
          // biome-ignore lint/suspicious/noArrayIndexKey: 같은 문장이 되풀이될 수 있다
          <li key={i}>{line}</li>
        ))}
      </ol>
    </details>
  );
}

function ResultModal({ room, play, onHide }: { room: Room; play: Play; onHide: () => void }) {
  const result = play.result;
  if (!result) return null;
  const order = room.players
    .map((p, seat) => ({ p, seat, score: result.scores[seat] ?? 0 }))
    .sort(
      (a, b) =>
        Number(result.winners.includes(b.seat)) - Number(result.winners.includes(a.seat)) ||
        b.score - a.score,
    );
  const won = result.winners.includes(room.you);
  return (
    <Modal title={won ? "이겼습니다! 🎉" : "게임이 끝났습니다"} onClose={onHide}>
      <ol className="ranking">
        {order.map(({ p, seat, score }) => (
          <li key={p.userId} className={result.winners.includes(seat) ? "win" : ""}>
            <i style={{ background: seatColor(seat) }} />
            <span>
              {result.winners.includes(seat) ? "👑 " : ""}
              {p.name}
            </span>
            <b>{score}</b>
          </li>
        ))}
      </ol>
      <div className="row">
        {room.players[room.you]?.userId === room.hostId ? (
          <Btn onClick={() => void roomCommand("again")}>같은 사람들과 다시</Btn>
        ) : (
          <small>방장이 다시 열면 대기실로 돌아갑니다.</small>
        )}
        <Btn kind="plain" onClick={() => void roomCommand("leave")}>
          나가기
        </Btn>
      </div>
    </Modal>
  );
}

function WaitingRoom({ room }: { room: Room }) {
  const [invite, setInvite] = useState("");
  const host = room.players[room.you]?.userId === room.hostId;
  const missing = room.game.minPlayers - room.players.length;
  return (
    <section className="waiting">
      <GameIcon id={room.game.id} />
      <p>{room.game.summary}</p>
      <ul className="members">
        {Array.from({ length: room.capacity }, (_, i) => {
          const p = room.players[i];
          return (
            <li key={p?.userId ?? `empty-${i}`} className={p ? "" : "vacant"}>
              <i style={{ background: p ? seatColor(i) : "transparent" }} />
              <span>
                {p ? p.name : "빈자리"}
                {p?.userId === room.hostId ? " 👑" : ""}
                {p && !p.connected ? " (연결 끊김)" : ""}
              </span>
              {host && p && i !== room.you && (
                <Btn kind="plain" onClick={() => void roomCommand("kick", { handle: p.name })}>
                  내보내기
                </Btn>
              )}
            </li>
          );
        })}
      </ul>
      {room.mode === "invite" && (
        <div className="form">
          <small>초대한 사람: {room.invited.length ? room.invited.join(", ") : "없음"}</small>
          {host && (
            <form
              className="row"
              onSubmit={(e) => {
                e.preventDefault();
                void roomCommand("invite", { handle: invite }).then((ok) => ok && setInvite(""));
              }}
            >
              <input
                value={invite}
                onChange={(e) => setInvite(e.target.value)}
                placeholder="초대할 아이디"
                aria-label="초대할 아이디"
              />
              <Btn submit disabled={!invite.trim()}>
                초대
              </Btn>
            </form>
          )}
        </div>
      )}
      {host ? (
        <Btn disabled={missing > 0} onClick={() => void roomCommand("start")}>
          {missing > 0 ? `${missing}명이 더 와야 합니다` : "게임 시작"}
        </Btn>
      ) : (
        <p className="empty">
          {missing > 0 ? `${missing}명이 더 와야 합니다.` : "방장이 시작하기를 기다리는 중입니다."}
        </p>
      )}
    </section>
  );
}
