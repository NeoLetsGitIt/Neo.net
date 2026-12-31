import { useEffect, useRef, useState } from "react";
import { duel } from "../../rules.json";
import { t } from "../text";
import { Duel } from "./Duel";
import {
  breakIn,
  closeKitchen,
  openKitchen,
  type Rival,
  retry,
  setName,
  start,
  useVersus,
} from "./session";
import "./versus.css";

/** 별명과 비밀번호의 길이. 서버(samples/Board)가 정한 것과 같다. */
const nameLength = { min: 2, max: 12 };
const passwordLength = 50;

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
    <dialog ref={box} className="versus" aria-label={t("versus.title")} onClose={onClose}>
      <h2>{t("versus.title")}</h2>
      {phase === "loading" && <p>{t("versus.loading")}</p>}
      {(phase === "failed" || phase === "kicked") && (
        <>
          <p>{t(`versus.${phase}`)}</p>
          <button type="button" className="serve wide" onClick={() => void retry()}>
            {t(phase === "failed" ? "common.reconnect" : "versus.play_here")}
          </button>
        </>
      )}
      {phase === "name" && (
        <>
          <p>{t("versus.name_why", duel.goal)}</p>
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
        {t("common.to_kitchen")}
      </button>
    </dialog>
  );
}

function NameForm({ onDone }: { onDone?(): void }) {
  const { name } = useVersus();
  const [value, setValue] = useState(name ?? "");
  return (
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
        maxLength={nameLength.max}
        placeholder={t("versus.name_rule", nameLength.min, nameLength.max)}
        aria-label={t("versus.name")}
        autoComplete="off"
      />
      <button type="submit" className="serve" disabled={value.trim().length < nameLength.min}>
        {t("versus.name_set")}
      </button>
    </form>
  );
}

function Ready() {
  const { name, room, rivals, online, record } = useVersus();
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
          {t("versus.my_name")} <b>{name}</b>
          <small>
            {t("versus.record", record.wins, record.losses)}
            {record.draws > 0 && t("versus.record_draws", record.draws)}
          </small>
        </p>
        <button type="button" className="quiet" onClick={() => setRenaming(true)}>
          {t("versus.name_change")}
        </button>
      </div>

      <h3>{t("versus.open")}</h3>
      {room ? (
        <div className="line">
          <p>{t(room.mode === "password" ? "versus.waiting_password" : "versus.waiting_anyone")}</p>
          <button type="button" className="quiet" onClick={() => void closeKitchen()}>
            {t("versus.close")}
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
            maxLength={passwordLength}
            placeholder={t("versus.password_optional")}
            aria-label={t("versus.password_optional_label")}
            autoComplete="off"
          />
          <button type="submit" className="serve" disabled={!online}>
            {t("versus.open")}
          </button>
        </form>
      )}

      <h3>{t("versus.others")}</h3>
      {others.length === 0 && <p className="none">{t("versus.nobody")}</p>}
      <ul>
        {others.map((rival) => (
          <li key={rival.id}>
            <div className="line">
              <span>
                <b>{rival.host}</b>
                {rival.mode === "password" && <small>{t("versus.password")}</small>}
              </span>
              {rival.status === "playing" ? (
                <small>{t("versus.playing")}</small>
              ) : (
                <button
                  type="button"
                  className="serve"
                  aria-label={t("versus.break_in_label", rival.host)}
                  disabled={!rival.canJoin || !online}
                  onClick={() =>
                    rival.mode === "password"
                      ? setAsking(asking === rival.id ? null : rival.id)
                      : void breakIn(rival.id)
                  }
                >
                  {t("versus.break_in")}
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
        maxLength={passwordLength}
        placeholder={t("versus.password")}
        aria-label={t("versus.password_label", rival.host)}
        autoComplete="off"
      />
      <button type="submit" className="serve" disabled={!password}>
        {t("versus.enter")}
      </button>
    </form>
  );
}
