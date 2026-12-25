// 웹 화면(clients/apps/board-web)을 앱용으로 빌드해 www/ 에 넣고, 기본 서버 주소(config.json)를 함께 담는다.
import { execSync } from "node:child_process";
import { copyFileSync, readFileSync } from "node:fs";
import { join } from "node:path";

const here = import.meta.dirname;
JSON.parse(readFileSync(join(here, "config.json"), "utf8")); // 잘못 고쳤으면 여기서 멈춘다
execSync("npm run build", {
  cwd: join(here, "../board-web"),
  env: { ...process.env, BOARD_APP: "1" },
  stdio: "inherit",
});
copyFileSync(join(here, "config.json"), join(here, "www/config.json"));
