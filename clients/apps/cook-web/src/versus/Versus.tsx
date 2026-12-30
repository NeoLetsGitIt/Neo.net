import { SocialLoginButtons } from "@neo/react/social";
import { useEffect, useRef, useState } from "react";
import { Duel } from "./Duel";
import {
  breakIn,
  closeKitchen,
  openKitchen,
  type Rival,
  retry,
  setName,
  signIn,
  start,
  useVersus,
} from "./session";
import "./versus.css";

/** 대전의 모든 것: 상대 목록 창과, 난입하면 바뀌는 대전 화면. */
export default function Versus(props: {
  open: boolean;
  onClose(): void;
  onStatus(status: "alone" | "waiting" | "playing"): void;
}) {
  const { open, onClose, onStatus } = props;
  const { room, phase, notice } = useVersus();
  useEffect(() => void start(), []);

  const status = room?.play ? "playing" : room ? "waiting" : "alone";
  useEffect(() => {
    // 연결을 다 하기 전에는 하던 판이 있는지 모른다
    if (phase !== "loading") onStatus(status);
  }, [status, phase, onStatus]);
  useEffect(() => {
    if (status === "playing") onClose();
  }, [status, onClose]);

  return (
    <>
      {room?.play ? <Duel key={room.play.view.startsAt} room={room} play={room.play} /> : null}
      {open && status !== "playing" && <Lobby onClose={onClose} />}
      {notice && (!open || status === "playing") && (
        <div key={notice.id} className="notice" role="status">
          {notice.text}
        </div>
      )}
    </>
  );
}

function Lobby({ onClose }: { onClose(): void }) {
  const { phase, notice } = useVersus();
  const box = useRef<HTMLDialogElement>(null);
  /** 열기 전에 있던 알림은 다시 보여 주지 않는다. */
  const [old] = useState(notice?.id);
  useEffect(() => {
    // 새로 고쳐 돌아왔을 때 이미 열려 있지 않게
    if (!box.current?.open) box.current?.showModal();
  }, []);
  return (
    <dialog ref={box} className="versus" aria-label="대전" onClose={onClose}>
      <h2>대전</h2>
      {phase === "loading" && <p>연결하는 중이에요.</p>}
      {(phase === "failed" || phase === "kicked") && (
        <>
          <p>
            {phase === "failed"
              ? "대전 서버에 연결하지 못했어요. 혼자 하기는 그대로 할 수 있어요."
              : "다른 창이나 보드게임에서 같은 계정으로 접속했어요."}
          </p>
          <button type="button" className="serve wide" onClick={() => void retry()}>
            {phase === "failed" ? "다시 연결" : "여기서 하기"}
          </button>
        </>
      )}
      {phase === "name" && (
        <>
          <p>
            같은 주문을 먼저 만들어 내면 1점, 먼저 5점이면 이겨요. 상대에게 보일 별명을 정하세요.
          </p>
          <NameForm />
        </>
      )}
      {phase === "ready" && <Ready />}
      {/* 창이 맨 위에 떠 있어 바깥의 알림은 가려진다 */}
      {notice && notice.id !== old && (
        <p key={notice.id} className="refused" role="alert">
          {notice.text}
        </p>
      )}
      <button type="button" className="quiet wide" onClick={() => box.current?.close()}>
        부엌으로
      </button>
    </dialog>
  );
}

function NameForm({ onDone }: { onDone?(): void }) {
  const { name, providers, isMember } = useVersus();
  const [value, setValue] = useState(name ?? "");
  const [leaving, setLeaving] = useState(false);
  return (
    <>
      <form
        className="line"
        onSubmit={(e) => {
          e.preventDefault();
          void setName(value.trim()).then((ok) => ok && onDone?.());
        }}
      >
        <input
          value={value}
          onChange={(e) => setValue(e.target.value)}
          maxLength={12}
          placeholder="한글·영문·숫자 2~12자"
          aria-label="별명"
          autoComplete="off"
        />
        <button type="submit" className="serve" disabled={value.trim().length < 2}>
          정하기
        </button>
      </form>
      {!isMember && providers.length > 0 && (
        <div className="social">
          <p>로그인하면 다른 기기에서도 이 별명을 써요. 안 해도 돼요.</p>
          <SocialLoginButtons
            providers={providers}
            disabled={leaving}
            onSelect={(provider) => {
              setLeaving(true);
              void signIn(provider).finally(() => setLeaving(false));
            }}
          />
        </div>
      )}
    </>
  );
}

function Ready() {
  const { name, room, rivals, online } = useVersus();
  const [renaming, setRenaming] = useState(false);
  const [password, setPassword] = useState("");
  /** 비밀번호를 묻고 있는 상대. */
  const [asking, setAsking] = useState<string | null>(null);
  const others = rivals.filter((r) => r.id !== room?.id);
  if (renaming) return <NameForm onDone={() => setRenaming(false)} />;
  return (
    <>
      <div className="line">
        <p>
          내 별명 <b>{name}</b>
        </p>
        <button type="button" className="quiet" onClick={() => setRenaming(true)}>
          바꾸기
        </button>
      </div>

      <h3>난입 받기</h3>
      {room ? (
        <div className="line">
          <p>
            {room.mode === "password"
              ? "비밀번호를 아는 사람을 기다려요."
              : "누구든 들어올 수 있어요."}{" "}
            요리하고 있으면 돼요.
          </p>
          <button type="button" className="quiet" onClick={() => void closeKitchen()}>
            그만 받기
          </button>
        </div>
      ) : (
        <form
          className="line"
          onSubmit={(e) => {
            e.preventDefault();
            void openKitchen(password);
          }}
        >
          <input
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            maxLength={50}
            placeholder="비밀번호 (없어도 돼요)"
            aria-label="난입 비밀번호, 없어도 돼요"
            autoComplete="off"
          />
          <button type="submit" className="serve" disabled={!online}>
            난입 받기
          </button>
        </form>
      )}

      <h3>요리하는 사람들</h3>
      {others.length === 0 && (
        <p className="none">
          지금은 난입을 받는 사람이 없어요. 친구에게 난입 받기를 눌러 달라고 하세요.
        </p>
      )}
      <ul>
        {others.map((rival) => (
          <li key={rival.id}>
            <div className="line">
              <span>
                <b>{rival.host}</b>
                {rival.mode === "password" && <small>비밀번호</small>}
              </span>
              {rival.status === "playing" ? (
                <small>대전 중</small>
              ) : (
                <button
                  type="button"
                  className="serve"
                  aria-label={`${rival.host}에게 난입`}
                  disabled={!rival.canJoin || !online}
                  onClick={() =>
                    rival.mode === "password"
                      ? setAsking(asking === rival.id ? null : rival.id)
                      : void breakIn(rival.id)
                  }
                >
                  난입
                </button>
              )}
            </div>
            {asking === rival.id && <PasswordForm rival={rival} />}
          </li>
        ))}
      </ul>
    </>
  );
}

function PasswordForm({ rival }: { rival: Rival }) {
  const [password, setPassword] = useState("");
  const field = useRef<HTMLInputElement>(null);
  useEffect(() => field.current?.focus(), []);
  return (
    <form
      className="line"
      onSubmit={(e) => {
        e.preventDefault();
        void breakIn(rival.id, password);
      }}
    >
      <input
        ref={field}
        value={password}
        onChange={(e) => setPassword(e.target.value)}
        maxLength={50}
        placeholder="비밀번호"
        aria-label={`${rival.host}의 비밀번호`}
        autoComplete="off"
      />
      <button type="submit" className="serve" disabled={!password}>
        들어가기
      </button>
    </form>
  );
}
