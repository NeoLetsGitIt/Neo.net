import { createRoot } from "react-dom/client";
import { App } from "./App";
import { start } from "./account";
import "./styles.css";

createRoot(document.getElementById("root") as HTMLElement).render(<App />);
void start();
