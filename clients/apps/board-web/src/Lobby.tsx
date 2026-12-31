import { useState } from "react";
import { GameIcon } from "./GameIcon";
import { needsIosHint, useInstall } from "./install";
import { SignOut, SocialLogin } from "./SocialLogin";
import { isApp, serverUrl } from "./server";
import { changeServer, createRoom, joinRoom, roomCommand, setHandle, useSession } from "./session";
import { isMuted, setMuted } from "./sound";
import { appName, t } from "./text";
import type { GameInfo, RoomMode, RoomSummary } from "./types";
import { Art, Btn, Modal } from "./ui";

const modeName: Record<RoomMode, string> = {
  public: t("lobby.public"),
  password: t("lobby.password"),
  invite: t("lobby.invite"),
};

/** 소리 켜기 · 끄기. */
export function SoundButton() {
  const [off, setOff] = useState(isMuted);
  return (
    <Btn
      kind="plain"
      className="round"
      label={off ? t("lobby.sound_on") : t("lobby.sound_off")}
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
        <h1>{appName}</h1>
        <SoundButton />
        <Btn kind="plain" onClick={() => setRenaming(true)}>
          {handle} ✎
        </Btn>
      </header>
      {install && (
        <Btn className="install" onClick={install}>
          {t("lobby.install")}
        </Btn>
      )}

      <section>
        <h2>{t("lobby.choose_game")}</h2>
        <div className="games">
          {games.map((g) => (
            <button type="button" className="game-card" key={g.id} onClick={() => setCreating(g)}>
              <GameIcon id={g.id} />
              <b>{g.name}</b>
              <small>
                {t(
                  "lobby.players_range",
                  g.minPlayers,
                  g.maxPlayers,
                  g.realTime ? t("lobby.real_time") : "",
                )}
              </small>
              <p>{g.summary}</p>
            </button>
          ))}
        </div>
      </section>

      <section>
        <div className="section-head">
          <h2>{t("lobby.sessions")}</h2>
          <select
            value={filter}
            onChange={(e) => setFilter(e.target.value)}
            aria-label={t("lobby.filter")}
          >
            <option value="">{t("lobby.all_games")}</option>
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
            <p>{t("lobby.no_sessions")}</p>
          </div>
        )}
        <ul className="rooms">
          {shown.map((r) => (
            <li key={r.id} className={r.canJoin ? "" : "closed"}>
              <GameIcon id={r.game} />
              <div className="room-text">
                <b>{r.title}</b>
                <small>{t("lobby.session_line", r.gameName, r.host, r.count, r.capacity)}</small>
              </div>
              <span className={`badge ${r.mode}`}>
                {modeName[r.mode]}
                {r.invited ? t("lobby.invited_mark") : ""}
              </span>
              {r.canJoin ? (
                <Btn onClick={() => (r.mode === "password" ? setAsking(r) : void joinRoom(r.id))}>
                  {t("lobby.join")}
                </Btn>
              ) : (
                <small className="reason">{r.reason}</small>
              )}
            </li>
          ))}
        </ul>
      </section>

      {needsIosHint && <p className="foot">{t("lobby.install_ios")}</p>}
      {isApp && (
        <p className="foot">
          {t("lobby.server_prefix", serverUrl)}
          <button type="button" className="link" onClick={changeServer}>
            {t("lobby.change")}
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
  const { rules } = useSession();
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
    <Modal title={t("lobby.create_title", game.name)} onClose={onClose}>
      <GameIcon id={game.id} />
      <form
        className="form"
        onSubmit={(e) => {
          e.preventDefault();
          void submit();
        }}
      >
        <label>
          {t("lobby.session_title")}
          <input
            value={title}
            onChange={(e) => setTitle(e.target.value)}
            maxLength={30}
            placeholder={t("lobby.title_hint")}
          />
        </label>
        <fieldset>
          <legend>{t("lobby.join_mode")}</legend>
          <div className="segments">
            {(["public", "password", "invite"] as const).map((m) => (
              <label key={m} className={mode === m ? "on" : ""}>
                <input type="radio" name="mode" checked={mode === m} onChange={() => setMode(m)} />
                {
                  {
                    public: t("lobby.anyone"),
                    password: t("lobby.password"),
                    invite: t("lobby.invite_by_id"),
                  }[m]
                }
              </label>
            ))}
          </div>
        </fieldset>
        {mode === "password" && (
          <label>
            {t("lobby.password")}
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
            {t("lobby.invite_ids")}
            <input value={invites} onChange={(e) => setInvites(e.target.value)} />
          </label>
        )}
        <label>
          <span>{t("lobby.capacity", capacity)}</span>
          <input
            type="range"
            min={game.minPlayers}
            max={game.maxPlayers}
            value={capacity}
            onChange={(e) => setCapacity(Number(e.target.value))}
          />
          <small>{t("lobby.capacity_hint", game.minPlayers, game.maxPlayers)}</small>
        </label>
        <details>
          <summary>{t("lobby.see_rules")}</summary>
          <ul className="rules">
            {rules[game.id]?.map((r) => (
              <li key={r}>{r}</li>
            ))}
          </ul>
        </details>
        <Btn submit disabled={mode === "password" && !password}>
          {t("lobby.create")}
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
            {t("lobby.play_alone")}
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
          {t("lobby.password")}
          <input
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            autoComplete="off"
          />
        </label>
        <Btn submit disabled={!password}>
          {t("lobby.join")}
        </Btn>
      </form>
    </Modal>
  );
}

function RenameForm({ current, onClose }: { current: string; onClose: () => void }) {
  const [value, setValue] = useState(current);
  return (
    <Modal title={t("lobby.my_account")} onClose={onClose}>
      <form
        className="form"
        onSubmit={(e) => {
          e.preventDefault();
          void setHandle(value).then(onClose);
        }}
      >
        <label>
          {t("lobby.id")}
          <input value={value} onChange={(e) => setValue(e.target.value)} maxLength={12} />
        </label>
        <Btn submit disabled={value.trim().length < 2}>
          {t("lobby.save")}
        </Btn>
      </form>
      <SocialLogin text={t("lobby.login_hint")} />
      <SignOut />
    </Modal>
  );
}
