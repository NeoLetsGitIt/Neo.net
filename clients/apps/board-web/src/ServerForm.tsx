import { useState } from "react";
import { checkServer, normalizeServer, saveServer, serverUrl } from "./server";
import { Art, Btn } from "./ui";

/** 앱을 처음 켰을 때: 붙을 서버 주소. */
export function ServerForm() {
  const [value, setValue] = useState(serverUrl ?? "");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  const submit = async () => {
    const origin = normalizeServer(value);
    if (!origin) {
      setError("주소를 다시 확인하세요.");
      return;
    }
    setBusy(true);
    setError("");
    if (!(await checkServer(origin))) setError(`${origin} 에서 보드게임 서버를 찾지 못했습니다.`);
    else await saveServer(origin).catch(() => setError("config.json 에 저장하지 못했습니다."));
    setBusy(false);
  };

  return (
    <form
      className="center welcome"
      onSubmit={(e) => {
        e.preventDefault();
        void submit();
      }}
    >
      <Art id="penguin-idle" className="hero" />
      <h1>네오 보드게임</h1>
      <p>접속할 서버 주소를 적으세요.</p>
      <input
        value={value}
        onChange={(e) => setValue(e.target.value)}
        placeholder="예: 192.168.0.10:5230"
        aria-label="서버 주소"
        inputMode="url"
        autoCapitalize="none"
        autoCorrect="off"
        spellCheck={false}
      />
      {error && (
        <p className="error" role="alert">
          {error}
        </p>
      )}
      <Btn submit disabled={busy || !value.trim()}>
        {busy ? "확인하는 중…" : "연결"}
      </Btn>
      {serverUrl && (
        <Btn kind="plain" onClick={() => window.location.reload()}>
          취소
        </Btn>
      )}
    </form>
  );
}
