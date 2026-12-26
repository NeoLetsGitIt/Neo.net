import { useEffect, useRef } from "react";

/** 앞서 닫힌 화면이 부른 history.back() 이 끝나는 때. 그 전에 새 기록을 쌓으면 새 화면이 대신 닫힌다. */
let settled: Promise<void> = Promise.resolve();

/** 폰의 뒤로 가기로 겹쳐 뜬 화면만 닫는다. */
export function useBackToClose(close: () => void) {
  const latest = useRef(close);
  latest.current = close;
  useEffect(() => {
    let pushed = false;
    let gone = false;
    // 바로 쌓지 않으므로 StrictMode 가 붙였다 뗐다 하는 동안에는 기록이 생기지 않는다
    settled.then(() => {
      if (gone) return;
      history.pushState({ neoOverlay: true }, "");
      pushed = true;
    });
    const back = () => {
      if (!pushed) return;
      pushed = false;
      latest.current();
    };
    addEventListener("popstate", back);
    return () => {
      gone = true;
      removeEventListener("popstate", back);
      if (!pushed) return;
      settled = new Promise((resolve) =>
        addEventListener("popstate", () => resolve(), { once: true }),
      );
      history.back();
    };
  }, []);
}
