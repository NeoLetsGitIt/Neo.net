import { SocialLoginButtons } from "@neo/react/social";
import { useState } from "react";
import { signInWith, signOut, useSession } from "./session";
import { t } from "./text";
import { Btn } from "./ui";

/** 소셜 로그인 단추. 서버에 키가 없으면 아무것도 보이지 않는다. */
export function SocialLogin({ text }: { text: string }) {
  const { providers, member } = useSession();
  const [leaving, setLeaving] = useState(false);
  if (member || providers.length === 0) return null;
  return (
    <div className="social">
      <p>{text}</p>
      <SocialLoginButtons
        providers={providers}
        disabled={leaving}
        onSelect={(provider) => {
          setLeaving(true);
          void signInWith(provider).finally(() => setLeaving(false));
        }}
      />
    </div>
  );
}

/** 회원이면 로그아웃. 손님은 로그아웃하면 계정을 잃으므로 보이지 않는다. */
export function SignOut() {
  const { member } = useSession();
  return member ? (
    <Btn kind="plain" onClick={() => void signOut()}>
      {t("account.logout")}
    </Btn>
  ) : null;
}
