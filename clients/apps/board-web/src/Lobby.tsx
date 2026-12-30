import { useState } from "react";
import { GameIcon } from "./GameIcon";
import { needsIosHint, useInstall } from "./install";
import { rules } from "./rules";
import { SignOut, SocialLogin } from "./SocialLogin";
import { isApp, serverUrl } from "./server";
import { changeServer, createRoom, joinRoom, roomCommand, setHandle, useSession } from "./session";
import { isMuted, setMuted } from "./sound";
import type { GameInfo, RoomMode, RoomSummary } from "./types";
import { Art, Btn, Modal } from "./ui";

const modeName: Record<RoomMode, string> = {
  public: "공개",
  password: "비밀번호",
  invite: "초대",
};

/** 소리 켜기 · 끄기. */
export function SoundButton() {
  const [off, setOff] = useState(isMuted);
  return (
    <Btn
      kind="plain"
      className="round"
      label={off ? "소리 켜기" : "소리 끄기"}
      onClick={() => {
        setMuted(!off);
        setOff(!off);
      }}
    >
      <Art id={off ? "sound-off" : "sound-on"} size={20} />
    </Btn>
  );
}

export function Lobby() {
  const { games, rooms, handle } = useSession();
  const [filter, setFilter] = useState("");
  const [creating, setCreating] = useState<GameInfo | null>(null);
  const [asking, setAsking] = useState<RoomSummary | null>(null);
  const [renaming, setRenaming] = useState(false);
  const install = useInstall();
  const shown = rooms.filter((r) => !filter || r.game === filter);

  return (
    <main className="lobby">
      <header className="top">
        <Art id="cat-happy" className="logo" />
        <h1>네오 보드게임</h1>
        <SoundButton />
        <Btn kind="plain" onClick={() => setRenaming(true)}>
          {handle} ✎
        </Btn>
      </header>
      {install && (
        <Btn className="install" onClick={install}>
          앱으로 설치
        </Btn>
      )}

      <section>
        <h2>게임을 골라 세션 만들기</h2>
        <div className="games">
          {games.map((g) => (
            <button type="button" className="game-card" key={g.id} onClick={() => setCreating(g)}>
              <GameIcon id={g.id} />
              <b>{g.name}</b>
              <small>
                {g.minPlayers}~{g.maxPlayers}명{g.realTime ? " · 실시간" : ""}
              </small>
              <p>{g.summary}</p>
            </button>
          ))}
        </div>
      </section>

      <section>
        <div className="section-head">
          <h2>세션 목록</h2>
          <select
            value={filter}
            onChange={(e) => setFilter(e.target.value)}
            aria-label="게임으로 거르기"
          >
            <option value="">모든 게임</option>
            {games.map((g) => (
              <option key={g.id} value={g.id}>
                {g.name}
              </option>
            ))}
          </select>
        </div>
        {shown.length === 0 && (
          <div className="empty">
            <Art id="panda-sleep" />
            <p>열린 세션이 없습니다. 위에서 게임을 골라 첫 세션을 만들어 보세요.</p>
          </div>
        )}
        <ul className="rooms">
          {shown.map((r) => (
            <li key={r.id} className={r.canJoin ? "" : "closed"}>
              <GameIcon id={r.game} />
              <div className="room-text">
                <b>{r.title}</b>
                <small>
                  {r.gameName} · 방장 {r.host} · {r.count}/{r.capacity}명
                </small>
              </div>
              <span className={`badge ${r.mode}`}>
                {modeName[r.mode]}
                {r.invited ? " 받음" : ""}
              </span>
              {r.canJoin ? (
                <Btn onClick={() => (r.mode === "password" ? setAsking(r) : void joinRoom(r.id))}>
                  참여
                </Btn>
              ) : (
                <small className="reason">{r.reason}</small>
              )}
            </li>
          ))}
        </ul>
      </section>

      {needsIosHint && (
        <p className="foot">공유 단추 → “홈 화면에 추가”를 누르면 앱처럼 쓸 수 있습니다.</p>
      )}
      {isApp && (
        <p className="foot">
          서버 {serverUrl}{" "}
          <button type="button" className="link" onClick={changeServer}>
            바꾸기
          </button>
        </p>
      )}

      {creating && <CreateForm game={creating} onClose={() => setCreating(null)} />}
      {asking && <PasswordForm room={asking} onClose={() => setAsking(null)} />}
      {renaming && <RenameForm current={handle ?? ""} onClose={() => setRenaming(false)} />}
    </main>
  );
}

function CreateForm({ game, onClose }: { game: GameInfo; onClose: () => void }) {
  const [title, setTitle] = useState("");
  const [mode, setMode] = useState<RoomMode>("public");
  const [capacity, setCapacity] = useState(Math.min(game.maxPlayers, Math.max(4, game.minPlayers)));
  const [password, setPassword] = useState("");
  const [invites, setInvites] = useState("");

  const submit = async () => {
    const done = await createRoom({
      game: game.id,
      title,
      mode,
      capacity,
      password,
      invites: invites.split(/[\s,]+/).filter(Boolean),
    });
    if (done) onClose();
  };

  return (
    <Modal title={`${game.name} 세션 만들기`} onClose={onClose}>
      <GameIcon id={game.id} />
      <form
        className="form"
        onSubmit={(e) => {
          e.preventDefault();
          void submit();
        }}
      >
        <label>
          제목
          <input
            value={title}
            onChange={(e) => setTitle(e.target.value)}
            maxLength={30}
            placeholder="비워 두면 자동으로 정합니다"
          />
        </label>
        <fieldset>
          <legend>참여 방식</legend>
          <div className="segments">
            {(["public", "password", "invite"] as const).map((m) => (
              <label key={m} className={mode === m ? "on" : ""}>
                <input type="radio" name="mode" checked={mode === m} onChange={() => setMode(m)} />
                {{ public: "아무나", password: "비밀번호", invite: "아이디 초대" }[m]}
              </label>
            ))}
          </div>
        </fieldset>
        {mode === "password" && (
          <label>
            비밀번호
            <input
              value={password}
              onChange={(e) => setPassword(e.target.value)}
              maxLength={50}
              autoComplete="off"
            />
          </label>
        )}
        {mode === "invite" && (
          <label>
            초대할 아이디 (쉼표나 띄어쓰기로 여러 명, 나중에 더 부를 수 있습니다)
            <input value={invites} onChange={(e) => setInvites(e.target.value)} />
          </label>
        )}
        <label>
          <span>최대 인원: {capacity}명</span>
          <input
            type="range"
            min={game.minPlayers}
            max={game.maxPlayers}
            value={capacity}
            onChange={(e) => setCapacity(Number(e.target.value))}
          />
          <small>
            {game.minPlayers}명부터 시작할 수 있고, {game.maxPlayers}명까지 됩니다.
          </small>
        </label>
        <details>
          <summary>규칙 보기</summary>
          <ul className="rules">
            {rules[game.id]?.map((r) => (
              <li key={r}>{r}</li>
            ))}
          </ul>
        </details>
        <Btn submit disabled={mode === "password" && !password}>
          세션 만들기
        </Btn>
        {game.minPlayers === 1 && (
          <Btn
            kind="plain"
            onClick={() =>
              void createRoom({
                game: game.id,
                title: "",
                mode: "invite",
                capacity: 1,
                password: "",
                invites: [],
              }).then((ok) => ok && roomCommand("start"))
            }
          >
            혼자 바로 하기
          </Btn>
        )}
      </form>
    </Modal>
  );
}

function PasswordForm({ room, onClose }: { room: RoomSummary; onClose: () => void }) {
  const [password, setPassword] = useState("");
  return (
    <Modal title={room.title} onClose={onClose}>
      <form
        className="form"
        onSubmit={(e) => {
          e.preventDefault();
          void joinRoom(room.id, password).then((ok) => ok && onClose());
        }}
      >
        <label>
          비밀번호
          <input
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            autoComplete="off"
          />
        </label>
        <Btn submit disabled={!password}>
          참여
        </Btn>
      </form>
    </Modal>
  );
}

function RenameForm({ current, onClose }: { current: string; onClose: () => void }) {
  const [value, setValue] = useState(current);
  return (
    <Modal title="내 계정" onClose={onClose}>
      <form
        className="form"
        onSubmit={(e) => {
          e.preventDefault();
          void setHandle(value).then(onClose);
        }}
      >
        <label>
          아이디
          <input value={value} onChange={(e) => setValue(e.target.value)} maxLength={12} />
        </label>
        <Btn submit disabled={value.trim().length < 2}>
          저장
        </Btn>
      </form>
      <SocialLogin text="로그인하면 이 아이디를 다른 기기에서도 쓸 수 있어요" />
      <SignOut />
    </Modal>
  );
}
