import { useState } from "react";
import { Backdrop } from "./Backdrop";
import { Lobby } from "./Lobby";
import { RoomScreen } from "./RoomScreen";
import { ServerForm } from "./ServerForm";
import { SocialLogin } from "./SocialLogin";
import { isApp, serverUrl } from "./server";
import { changeServer, dismissInvite, joinRoom, setHandle, useSession } from "./session";
import { Art, Btn } from "./ui";

export function App() {
  const { phase, room, toast, online, invites } = useSession();
  return (
    <>
      <Backdrop game={phase === "ready" ? room?.game.id : undefined} />
      {phase === "loading" && (
        <div className="center">
          <Art id="star" className="hero bob" />
          불러오는 중…
        </div>
      )}
      {phase === "server" && <ServerForm />}
      {phase === "failed" && (
        <div className="center">
          <Art id="rabbit-sad" className="hero" />
          <p>
            서버에 연결하지 못했습니다.
            {isApp && (
              <>
                <br />
                {serverUrl}
              </>
            )}
          </p>
          <Btn onClick={() => window.location.reload()}>다시 시도</Btn>
          {isApp && (
            <Btn kind="plain" onClick={changeServer}>
              서버 주소 바꾸기
            </Btn>
          )}
        </div>
      )}
      {phase === "kicked" && (
        <div className="center">
          <Art id="koala-sleep" className="hero" />
          <p>다른 창이나 기기에서 같은 계정으로 접속했습니다.</p>
          <Btn onClick={() => window.location.reload()}>여기서 계속하기</Btn>
        </div>
      )}
      {phase === "handle" && <HandleForm />}
      {phase === "ready" && (room ? <RoomScreen room={room} /> : <Lobby />)}
      {phase === "ready" && !online && <div className="offline">다시 연결하는 중…</div>}
      {phase === "ready" && !room && invites.length > 0 && (
        <div className="invites">
          {invites.map((i) => (
            <div className="invite-card" key={i.id}>
              <span>
                <b>{i.from}</b>님이 {i.gameName} “{i.title}”에 초대했습니다.
              </span>
              <Btn onClick={() => void joinRoom(i.id)}>참여</Btn>
              <Btn kind="plain" onClick={() => dismissInvite(i.id)}>
                닫기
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
      <h1>네오 보드게임</h1>
      <p>
        게임에서 쓸 아이디를 정하세요.
        <br />
        친구가 이 아이디로 나를 초대할 수 있습니다.
      </p>
      <input
        value={value}
        onChange={(e) => setValue(e.target.value)}
        maxLength={12}
        placeholder="한글·영문·숫자 2~12자"
        aria-label="아이디"
      />
      <Btn submit disabled={value.trim().length < 2}>
        시작하기
      </Btn>
      <SocialLogin text="전에 쓰던 계정이 있거나 다른 기기에서도 이어 하려면" />
    </form>
  );
}
