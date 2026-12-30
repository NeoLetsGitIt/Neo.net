import { SocialLoginButtons } from "@neo/react/social";
import { useState } from "react";
import { choose, type Kitchen, retry, signIn, signOut, useAccount, useSaving } from "./account";
import { dishes, foundDishes, levelOf } from "./game";
import { Coins } from "./Status";

/** 부엌에 들어가기 전: 로그인, 연결하지 못했을 때. */
export function Login() {
  const { phase, providers, hasOld, notice } = useAccount();
  const [leaving, setLeaving] = useState(false);
  if (phase === "loading") return <p className="entry-wait">부엌 불을 켜는 중이에요.</p>;
  return (
    <main className="entry">
      <h1>모락모락 부엌</h1>
      <section>
        {phase === "out" && (
          <>
            <p>로그인하면 폰과 PC에서 같은 부엌을 이어서 해요.</p>
            {hasOld && (
              <p className="moving">이 기기에서 하던 판과 요리책, 코인도 계정으로 옮겨요.</p>
            )}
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
        {phase === "failed" && (
          <p>서버에 연결하지 못했어요. 인터넷 연결을 확인하고 다시 해 보세요.</p>
        )}
        {phase === "outdated" && <p>게임이 새로워졌어요. 새로 고치면 이어서 할 수 있어요.</p>}
        {phase !== "out" && (
          <button type="button" className="serve wide" onClick={retry}>
            {phase === "failed" ? "다시 연결" : "새로 고침"}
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
    ? new Date(theirsAt).toLocaleString("ko", {
        month: "long",
        day: "numeric",
        hour: "numeric",
        minute: "2-digit",
      })
    : "";
  const [picked, setPicked] = useState<"mine" | "theirs">("theirs");
  return (
    <main className="entry">
      <h1>모락모락 부엌</h1>
      <section>
        <h2>어느 부엌으로 이어 할까요?</h2>
        <p>이 기기와 계정에 서로 다른 부엌이 있어요. 고르지 않은 부엌은 사라져요.</p>
        <div className="kitchens" role="radiogroup" aria-label="이어 할 부엌">
          {(["theirs", "mine"] as const).map((which) => (
            <label key={which} className={picked === which ? "on" : undefined}>
              <input
                type="radio"
                name="kitchen"
                checked={picked === which}
                onChange={() => setPicked(which)}
              />
              <b>{which === "mine" ? "이 기기의 부엌" : "계정의 부엌"}</b>
              <small>{which === "theirs" && when ? `${when}에 저장` : "이 기기에서 하던 것"}</small>
              <Summary kitchen={props[which]} />
            </label>
          ))}
        </div>
        <button type="button" className="serve wide" onClick={() => choose(picked)}>
          {picked === "mine" ? "이 기기의 부엌으로 이어 하기" : "계정의 부엌으로 이어 하기"}
        </button>
      </section>
    </main>
  );
}

const Summary = ({ kitchen: { game } }: { kitchen: Kitchen }) => (
  <span className="summary">
    <span>{`레벨 ${levelOf(game.xp).level}`}</span>
    <span>{`요리 ${foundDishes(game)}/${dishes.length}`}</span>
    <Coins count={game.coins} />
  </span>
);

const statuses = {
  saved: "계정에 저장했어요.",
  saving: "계정에 저장하는 중이에요.",
  offline: "연결이 끊겨 이 기기에만 저장했어요. 이어지면 계정에 저장해요.",
};
/** 내 계정 창의 안쪽. */
export function MyAccount() {
  const { name } = useAccount();
  const saving = useSaving();
  const [leaving, setLeaving] = useState(false);
  return (
    <>
      <h2>내 계정</h2>
      <p>{name ? `${name} 님으로 로그인했어요.` : "이 브라우저의 손님으로 하고 있어요."}</p>
      <p role="status">{saving && statuses[saving.status]}</p>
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
          로그아웃
        </button>
      )}
    </>
  );
}

/** 저장하지 못하고 있을 때만 보인다. */
export const Unsaved = () =>
  useSaving()?.status === "offline" ? (
    <p className="unsaved" role="status">
      연결이 끊겨 이 기기에만 저장하고 있어요.
    </p>
  ) : null;
