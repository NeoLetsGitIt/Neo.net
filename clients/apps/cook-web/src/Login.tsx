import { SocialLoginButtons } from "@neo/react/social";
import { useState } from "react";
import app from "../app.json";
import { choose, type Kitchen, retry, signIn, signOut, useAccount, useSaving } from "./account";
import { dishes, foundDishes, levelOf } from "./game";
import { Coins } from "./Status";
import { locale, t } from "./text";

/** 부엌에 들어가기 전: 로그인, 연결하지 못했을 때. */
export function Login() {
  const { phase, providers, hasOld, notice } = useAccount();
  const [leaving, setLeaving] = useState(false);
  if (phase === "loading") return <p className="entry-wait">{t("login.loading")}</p>;
  return (
    <main className="entry">
      <h1>{app.name}</h1>
      <section>
        {phase === "out" && (
          <>
            <p>{t("login.why")}</p>
            {hasOld && <p className="moving">{t("login.move")}</p>}
            <SocialLoginButtons
              providers={providers}
              disabled={leaving}
              onSelect={(provider) => {
                setLeaving(true);
                void signIn(provider).finally(() => setLeaving(false));
              }}
            />
          </>
        )}
        {phase === "failed" && <p>{t("login.failed")}</p>}
        {phase === "outdated" && <p>{t("login.outdated")}</p>}
        {phase !== "out" && (
          <button type="button" className="serve wide" onClick={retry}>
            {t(phase === "failed" ? "common.reconnect" : "login.refresh")}
          </button>
        )}
        {notice && (
          <p className="refused" role="alert">
            {notice}
          </p>
        )}
      </section>
    </main>
  );
}

/** 두 군데서 따로 한 부엌이 있다. */
export function Choice(props: { mine: Kitchen; theirs: Kitchen; theirsAt: string | null }) {
  const { theirsAt } = props;
  const when = theirsAt
    ? new Date(theirsAt).toLocaleString(locale, {
        month: "long",
        day: "numeric",
        hour: "numeric",
        minute: "2-digit",
      })
    : "";
  const [picked, setPicked] = useState<"mine" | "theirs">("theirs");
  return (
    <main className="entry">
      <h1>{app.name}</h1>
      <section>
        <h2>{t("choice.title")}</h2>
        <p>{t("choice.text")}</p>
        <div className="kitchens" role="radiogroup" aria-label={t("choice.label")}>
          {(["theirs", "mine"] as const).map((which) => (
            <label key={which} className={picked === which ? "on" : undefined}>
              <input
                type="radio"
                name="kitchen"
                checked={picked === which}
                onChange={() => setPicked(which)}
              />
              <b>{t(`choice.${which}`)}</b>
              <small>
                {which === "theirs" && when
                  ? t("choice.theirs_about", when)
                  : t("choice.mine_about")}
              </small>
              <Summary kitchen={props[which]} />
            </label>
          ))}
        </div>
        <button type="button" className="serve wide" onClick={() => choose(picked)}>
          {t(`choice.keep_${picked}`)}
        </button>
      </section>
    </main>
  );
}

const Summary = ({ kitchen: { game } }: { kitchen: Kitchen }) => (
  <span className="summary">
    <span>{t("common.level", levelOf(game.xp).level)}</span>
    <span>{t("choice.dishes", foundDishes(game), dishes.length)}</span>
    <Coins count={game.coins} />
  </span>
);

/** 내 계정 창의 안쪽. */
export function MyAccount() {
  const { name } = useAccount();
  const saving = useSaving();
  const [leaving, setLeaving] = useState(false);
  return (
    <>
      <h2>{t("account.title")}</h2>
      <p>{name ? t("account.name", name) : t("account.guest")}</p>
      <p role="status">{saving && t(`saving.${saving.status}`)}</p>
      {name && (
        <button
          type="button"
          className="quiet wide"
          disabled={leaving}
          onClick={() => {
            setLeaving(true);
            void signOut();
          }}
        >
          {t("account.logout")}
        </button>
      )}
    </>
  );
}

/** 저장하지 못하고 있을 때만 보인다. */
export const Unsaved = () =>
  useSaving()?.status === "offline" ? (
    <p className="unsaved" role="status">
      {t("saving.offline_short")}
    </p>
  ) : null;
