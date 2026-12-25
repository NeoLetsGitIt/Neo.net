import { createRoot } from "react-dom/client";
import { App } from "./App";
import { setupInstall } from "./install";
import { start } from "./session";
import { listenForTaps } from "./sound";
import "./styles.css";

createRoot(document.getElementById("root") as HTMLElement).render(<App />);
setupInstall();
listenForTaps();
void start();
