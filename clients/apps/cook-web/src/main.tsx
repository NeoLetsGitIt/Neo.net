import { createRoot } from "react-dom/client";
import { App } from "./App";
import { start } from "./account";
import { appName, locale } from "./text";
import "./styles.css";

// index.html 에는 한국어 이름이 들어 있다. 언어가 늘면 고른 언어로 바뀐다
document.title = appName;
document.documentElement.lang = locale;
createRoot(document.getElementById("root") as HTMLElement).render(<App />);
void start();
