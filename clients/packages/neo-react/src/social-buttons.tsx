import type { CSSProperties, ReactNode } from "react";
import { useNeoText } from "./i18n";

/**
 * @neo/react/social — 소셜 로그인 버튼 (웹). 제공자마다 정해진 색과 로고를 쓰므로 테마를 따르지 않는다.
 * Tailwind · react-query 가 필요 없어 어느 React 웹 앱에서나 쓴다.
 */
export interface SocialProvider {
  /** 서버의 제공자 이름 (Google · KakaoTalk · Naver). 모르는 이름이면 로고 없는 버튼. */
  name: string;
  displayName: string;
}

export interface SocialLoginButtonsProps {
  providers: readonly SocialProvider[];
  onSelect: (provider: string) => void;
  disabled?: boolean;
  className?: string;
}

interface Brand {
  background: string;
  color: string;
  border: string;
  box: string;
  logo: ReactNode;
}

const brands: Record<string, Brand> = {
  Google: {
    background: "#ffffff",
    color: "#1f1f1f",
    border: "#747775",
    box: "0 0 48 48",
    logo: (
      <>
        <path
          fill="#EA4335"
          d="M24 9.5c3.54 0 6.71 1.22 9.21 3.6l6.85-6.85C35.9 2.38 30.47 0 24 0 14.62 0 6.51 5.38 2.56 13.22l7.98 6.19C12.43 13.72 17.74 9.5 24 9.5z"
        />
        <path
          fill="#4285F4"
          d="M46.98 24.55c0-1.57-.15-3.09-.38-4.55H24v9.02h12.94c-.58 2.96-2.26 5.48-4.78 7.18l7.73 6c4.51-4.18 7.09-10.36 7.09-17.65z"
        />
        <path
          fill="#FBBC05"
          d="M10.53 28.59c-.48-1.45-.76-2.99-.76-4.59s.27-3.14.76-4.59l-7.98-6.19C.92 16.46 0 20.12 0 24c0 3.88.92 7.54 2.56 10.78l7.97-6.19z"
        />
        <path
          fill="#34A853"
          d="M24 48c6.48 0 11.93-2.13 15.89-5.81l-7.73-6c-2.15 1.45-4.92 2.3-8.16 2.3-6.26 0-11.57-4.22-13.47-9.91l-7.98 6.19C6.51 42.62 14.62 48 24 48z"
        />
      </>
    ),
  },
  KakaoTalk: {
    background: "#fee500",
    color: "rgba(0, 0, 0, 0.85)",
    border: "#fee500",
    box: "0 0 24 24",
    logo: (
      <path
        fill="#000000"
        d="M12 3C6.48 3 2 6.54 2 10.9c0 2.82 1.87 5.29 4.68 6.69l-.95 3.5c-.08.31.27.56.54.38l4.18-2.77c.51.05 1.03.08 1.55.08 5.52 0 10-3.54 10-7.88S17.52 3 12 3z"
      />
    ),
  },
  Naver: {
    background: "#03c75a",
    color: "#ffffff",
    border: "#03c75a",
    box: "0 0 24 24",
    logo: <path fill="#ffffff" d="M15.7 12.9 8.1 2H2v20h6.3V11.1L15.9 22H22V2h-6.3z" />,
  },
};

const button: CSSProperties = {
  display: "flex",
  alignItems: "center",
  justifyContent: "center",
  gap: 10,
  width: "100%",
  minHeight: 44,
  padding: "0 14px",
  borderWidth: 1,
  borderStyle: "solid",
  borderRadius: 10,
  fontSize: 15,
  fontWeight: 600,
  cursor: "pointer",
};

export function SocialLoginButtons(props: SocialLoginButtonsProps) {
  const t = useNeoText();
  if (props.providers.length === 0) return null;
  return (
    <div className={props.className} style={{ display: "grid", gap: 8 }}>
      {props.providers.map(({ name, displayName }) => {
        const brand = brands[name];
        return (
          <button
            key={name}
            type="button"
            disabled={props.disabled}
            onClick={() => props.onSelect(name)}
            style={{
              ...button,
              background: brand?.background ?? "transparent",
              color: brand?.color ?? "inherit",
              borderColor: brand?.border ?? "currentColor",
              opacity: props.disabled ? 0.6 : 1,
            }}
          >
            {brand && (
              <svg viewBox={brand.box} width={18} height={18} aria-hidden="true">
                {brand.logo}
              </svg>
            )}
            {t("neo.login.continue_with", displayName)}
          </button>
        );
      })}
    </div>
  );
}
