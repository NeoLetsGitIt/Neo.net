import { useState } from "react";
import { checkServer } from "./check-server";
import { normalizeServer, saveServer, serverUrl } from "./server";
import { appName, t } from "./text";
import { Art, Btn } from "./ui";

/** 앱을 처음 켰을 때: 붙을 서버 주소. */
export function ServerForm() {
  const [value, setValue] = useState(serverUrl ?? "");
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState("");

  const submit = async () => {
    const origin = normalizeServer(value);
    if (!origin) {
      setError(t("connect.check_address"));
      return;
    }
    setBusy(true);
    setError("");
    if (!(await checkServer(origin))) setError(t("connect.not_found", origin));
    else await saveServer(origin).catch(() => setError(t("connect.config_save_failed")));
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
      <h1>{appName}</h1>
      <p>{t("connect.address_hint")}</p>
      <input
        value={value}
        onChange={(e) => setValue(e.target.value)}
        placeholder={t("connect.address_example")}
        aria-label={t("connect.address")}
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
        {busy ? t("connect.checking") : t("connect.connect")}
      </Btn>
      {serverUrl && (
        <Btn kind="plain" onClick={() => window.location.reload()}>
          {t("connect.cancel")}
        </Btn>
      )}
    </form>
  );
}
