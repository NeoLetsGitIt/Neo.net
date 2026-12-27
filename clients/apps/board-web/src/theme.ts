/** 이 게임의 원래 모습. styles/base.css 의 기본값이라 따로 입힐 것이 없다. */
const ORIGINAL = "toy";

/**
 * 서버 설정의 테마(Neo:Theme:Name)를 입힌다. toy 가 아니면 html 에 themed 를 달아 styles/themed.css 의 규칙을 켠다.
 * 서버에 닿지 못하거나 옛 서버면 원래 모습 그대로다. 화면을 오래 비워 두지 않게 잠깐만 기다린다 (늦게 와도 입혀진다).
 */
export function applyTheme(server: string | null, waitMs = 1500): Promise<void> {
  if (!server) return Promise.resolve();
  const link = document.createElement("link");
  link.rel = "stylesheet";
  link.href = `${server}/neo/theme.css`;
  const done = new Promise<void>((resolve) => {
    link.onload = () => {
      const root = document.documentElement;
      const name = getComputedStyle(root).getPropertyValue("--neo-theme").trim();
      root.classList.toggle("themed", name !== "" && name !== ORIGINAL);
      resolve();
    };
    link.onerror = () => resolve();
  });
  document.head.append(link);
  return Promise.race([done, new Promise<void>((resolve) => setTimeout(resolve, waitMs))]);
}
