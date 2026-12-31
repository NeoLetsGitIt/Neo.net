import { useState } from "react";
import { Backdrop } from "./Backdrop";
import { Lobby } from "./Lobby";
import { RoomScreen } from "./RoomScreen";
import { ServerForm } from "./ServerForm";
import { SocialLogin } from "./SocialLogin";
import { isApp, serverUrl } from "./server";
import { changeServer, dismissInvite, joinRoom, setHandle, useSession } from "./session";
import { appName, t } from "./text";
import { Art, Btn } from "./ui";

export function App() {
  const { phase, room, toast, online, invites } = useSession();
  return (
    <>
      <Backdrop game={phase === "ready" ? room?.game.id : undefined} />
      {phase === "loading" && (
        <div className="center">
          <Art id="star" className="hero bob" />
          {t("connect.loading")}
        </div>
      )}
      {phase === "server" && <ServerForm />}
      {phase === "failed" && (
        <div className="center">
          <Art id="rabbit-sad" className="hero" />
          <p>
            {t("connect.failed")}
            {isApp && (
              <>
                <br />
                {serverUrl}
              </>
            )}
          </p>
          <Btn onClick={() => window.location.reload()}>{t("connect.retry")}</Btn>
          {isApp && (
            <Btn kind="plain" onClick={changeServer}>
              {t("connect.change_address")}
            </Btn>
          )}
        </div>
      )}
      {phase === "kicked" && (
        <div className="center">
          <Art id="koala-sleep" className="hero" />
          <p>{t("connect.replaced")}</p>
          <Btn onClick={() => window.location.reload()}>{t("connect.continue_here")}</Btn>
        </div>
      )}
      {phase === "handle" && <HandleForm />}
      {phase === "ready" && (room ? <RoomScreen room={room} /> : <Lobby />)}
      {phase === "ready" && !online && <div className="offline">{t("connect.reconnecting")}</div>}
      {phase === "ready" && !room && invites.length > 0 && (
        <div className="invites">
          {invites.map((i) => (
            <div className="invite-card" key={i.id}>
              <span>
                <b>{i.from}</b>
                {t("connect.invited", i.gameName, i.title)}
              </span>
              <Btn onClick={() => void joinRoom(i.id)}>{t("connect.join")}</Btn>
              <Btn kind="plain" onClick={() => dismissInvite(i.id)}>
                {t("connect.close")}
              </Btn>
            </div>
          ))}
        </div>
      )}
      {toast && (
        <div className="toast" role="status" key={toast.id}>
          {toast.text}
        </div>
      )}
    </>
  );
}

/** 첫 화면에서 손님을 맞는 동물들. */
function Friends() {
  return (
    <div className="friends" aria-hidden="true">
      <Art id="penguin-idle" />
      <Art id="cat-happy" />
      <Art id="rabbit-idle" />
    </div>
  );
}

function HandleForm() {
  const [value, setValue] = useState("");
  return (
    <form
      className="center welcome"
      onSubmit={(e) => {
        e.preventDefault();
        void setHandle(value);
      }}
    >
      <Friends />
      <h1>{appName}</h1>
      <p>
        {t("connect.choose_id")}
        <br />
        {t("connect.id_use")}
      </p>
      <input
        value={value}
        onChange={(e) => setValue(e.target.value)}
        maxLength={12}
        placeholder={t("connect.id_rule")}
        aria-label={t("connect.id")}
      />
      <Btn submit disabled={value.trim().length < 2}>
        {t("connect.start")}
      </Btn>
      <SocialLogin text={t("connect.have_account")} />
    </form>
  );
}
