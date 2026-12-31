import { type ComponentType, useEffect, useState } from "react";
import { animals } from "./art";
import { GameIcon } from "./GameIcon";
import { BugChase } from "./games/BugChase";
import { CastleRoads } from "./games/CastleRoads";
import { Chess } from "./games/Chess";
import { ColorCards } from "./games/ColorCards";
import { CornerBlocks } from "./games/CornerBlocks";
import { DiceCasino } from "./games/DiceCasino";
import { type DrawOutcome, DrawResult } from "./games/DrawSetup";
import { FruitBell } from "./games/FruitBell";
import { GemMerchant } from "./games/GemMerchant";
import { Go } from "./games/Go";
import { IslandVillage } from "./games/IslandVillage";
import { Janggi } from "./games/Janggi";
import { LadderDraw } from "./games/LadderDraw";
import { ParkingEscape } from "./games/ParkingEscape";
import { PinballDraw } from "./games/PinballDraw";
import { PlaneSpin } from "./games/PlaneSpin";
import { SecretCode } from "./games/SecretCode";
import { Sudoku } from "./games/Sudoku";
import { TileRummy } from "./games/TileRummy";
import { WildShootout } from "./games/WildShootout";
import { WorldEstate } from "./games/WorldEstate";
import { SoundButton } from "./Lobby";
import { act, roomCommand, useSession } from "./session";
import { sound } from "./sound";
import { t } from "./text";
import type { GameProps, Play, Room } from "./types";
import { Art, Avatar, Btn, Countdown, Modal, seatColor } from "./ui";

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
  "world-estate": WorldEstate,
  "island-village": IslandVillage,
  "corner-blocks": CornerBlocks,
  chess: Chess,
  janggi: Janggi,
  go: Go,
  sudoku: Sudoku,
  "parking-escape": ParkingEscape,
  "pinball-draw": PinballDraw,
  "ladder-draw": LadderDraw,
};

export function RoomScreen({ room }: { room: Room }) {
  const { rules } = useSession();
  const [showRules, setShowRules] = useState(false);
  const [leaving, setLeaving] = useState(false);
  const [hideResult, setHideResult] = useState<number | null>(null);
  const play = room.status === "waiting" ? null : room.play;
  const Screen = screens[room.game.id];
  const mine = !!play && !play.result && play.waiting.includes(room.you) && !room.game.realTime;
  const over = !!play?.result;
  // 뽑기는 이기고 지는 자리가 아니라 뽑힌 이름을 보여 준다
  const outcome = (play?.view as { outcome?: DrawOutcome[] | null } | null)?.outcome;
  const won = !!outcome || !!play?.result?.winners.includes(room.you);
  useEffect(() => {
    if (mine) sound("turn");
  }, [mine]);
  useEffect(() => {
    if (over) sound(won ? "win" : "end");
  }, [over, won]);
  const leave = () => (room.status === "playing" ? setLeaving(true) : void roomCommand("leave"));

  return (
    <main className="room">
      <header className="top">
        <div className="room-title">
          <b>{room.title}</b>
          <small>{room.game.name}</small>
        </div>
        <SoundButton />
        <Btn kind="plain" onClick={() => setShowRules(true)}>
          {t("room.rules")}
        </Btn>
        <Btn kind="plain" onClick={leave}>
          {t("room.leave")}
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

      {play?.result &&
        hideResult !== room.seq &&
        (outcome ? (
          <Modal title={t("room.drawn")} onClose={() => setHideResult(room.seq)}>
            <Confetti />
            <DrawResult outcome={outcome} />
            <Again room={room} draw />
          </Modal>
        ) : (
          <ResultModal room={room} play={play} onHide={() => setHideResult(room.seq)} />
        ))}
      {play?.result && hideResult === room.seq && (
        <div className="floating">
          <Btn onClick={() => setHideResult(null)}>{t("room.see_result")}</Btn>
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
        <Modal title={t("room.leave_title")} onClose={() => setLeaving(false)}>
          <p>{t("room.leave_body")}</p>
          <div className="row">
            <Btn kind="danger" onClick={() => void roomCommand("leave")}>
              {t("room.leave")}
            </Btn>
            <Btn kind="plain" onClick={() => setLeaving(false)}>
              {t("room.stay")}
            </Btn>
          </div>
        </Modal>
      )}
    </main>
  );
}

function TurnBar({ room, play }: { room: Room; play: Play }) {
  const mine = play.waiting.includes(room.you);
  // 뽑기는 이긴 자리가 없으니 우는 얼굴도 없다
  const winners = room.game.minPlayers > 1 ? play.result?.winners : undefined;
  return (
    <div className={`turnbar ${mine && !room.game.realTime ? "mine" : ""}`}>
      <div className="seats">
        {room.players.map((p, i) => (
          <span
            key={p.userId}
            className={`seat ${play.waiting.includes(i) ? "now" : ""} ${p.away ? "away" : ""}`}
            style={{ "--seat": seatColor(i) } as React.CSSProperties}
          >
            <Avatar
              seat={i}
              mood={winners ? (winners.includes(i) ? "happy" : "sad") : p.away ? "sleep" : "idle"}
            />
            <b>{i === room.you ? t("common.me") : p.name}</b>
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
      <summary>{log[log.length - 1] ?? t("room.log")}</summary>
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
  const tie = room.players.length > 1 && result.winners.length === room.players.length;
  // 둘이 두는 게임과 퍼즐은 끝난 까닭을 한 줄로 보낸다
  const ending = (play.view as { ending?: string | null }).ending;
  return (
    <Modal title={tie ? t("room.draw") : won ? t("room.won") : t("room.over")} onClose={onHide}>
      {won && <Confetti />}
      <Art
        id={won ? "star" : `${animals[room.you % animals.length]}-sad`}
        className={`trophy ${won ? "bob" : ""}`}
      />
      {ending && <p className="ending">{ending}</p>}
      <ol className="ranking">
        {order.map(({ p, seat, score }) => (
          <li key={p.userId} className={result.winners.includes(seat) ? "win" : ""}>
            <Avatar seat={seat} mood={result.winners.includes(seat) ? "happy" : "sad"} />
            <span>
              {p.name}
              {result.winners.includes(seat) && <Art id="crown" className="crown" />}
            </span>
            <b>{score}</b>
          </li>
        ))}
      </ol>
      <Again room={room} />
    </Modal>
  );
}

function Again({ room, draw }: { room: Room; draw?: boolean }) {
  return (
    <div className="row">
      {room.players[room.you]?.userId !== room.hostId ? (
        <small>{t("room.host_reopens")}</small>
      ) : (
        <Btn
          onClick={() =>
            // 뽑기는 대기실을 거치지 않고 바로 한 번 더
            void roomCommand("again").then((ok) => ok && draw && roomCommand("start"))
          }
        >
          {draw ? t("room.draw_again") : t("room.again")}
        </Btn>
      )}
      <Btn kind="plain" onClick={() => void roomCommand("leave")}>
        {t("room.leave")}
      </Btn>
    </div>
  );
}

const paper = ["#ff5d7d", "#ffc02e", "#46bf72", "#4a94f7", "#b58cf2"];
function Confetti() {
  return (
    <div className="confetti" aria-hidden="true">
      {Array.from({ length: 36 }, (_, i) => (
        <i
          // biome-ignore lint/suspicious/noArrayIndexKey: 순서가 바뀌지 않는 장식이다
          key={`piece-${i + 1}`}
          style={{
            left: `${(i * 37) % 100}%`,
            background: paper[i % paper.length],
            animationDelay: `${(i % 9) * 0.13}s`,
            animationDuration: `${1.9 + (i % 5) * 0.25}s`,
          }}
        />
      ))}
    </div>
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
              {p ? (
                <Avatar seat={i} mood={p.connected ? "happy" : "sleep"} />
              ) : (
                <span className="avatar none">?</span>
              )}
              <span>
                {p ? p.name : t("room.empty_seat")}
                {p?.userId === room.hostId && <Art id="crown" className="crown" />}
                {p && !p.connected ? t("room.offline_mark") : ""}
              </span>
              {host && p && i !== room.you && (
                <Btn kind="plain" onClick={() => void roomCommand("kick", { handle: p.name })}>
                  {t("room.kick")}
                </Btn>
              )}
            </li>
          );
        })}
      </ul>
      {room.mode === "invite" && (
        <div className="form">
          <small>
            {t(
              "room.invited_list",
              room.invited.length ? room.invited.join(", ") : t("room.nobody"),
            )}
          </small>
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
                placeholder={t("room.invite_id")}
                aria-label={t("room.invite_id")}
              />
              <Btn submit disabled={!invite.trim()}>
                {t("room.invite")}
              </Btn>
            </form>
          )}
        </div>
      )}
      {host ? (
        <Btn disabled={missing > 0} onClick={() => void roomCommand("start")}>
          {missing > 0 ? t("room.more_needed", missing) : t("room.start")}
        </Btn>
      ) : (
        <p className="empty">
          {missing > 0 ? t("room.more_needed_native", missing) : t("room.waiting_host")}
        </p>
      )}
    </section>
  );
}
