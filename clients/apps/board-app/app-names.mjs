// 포장 앱(Android · iOS)과 전용 앱(Godot)의 이름을 문구 파일의 이름과 같게 한다. 이름을 바꿨을 때 돌린다: node app-names.mjs
// 설치 파일의 이름은 빌드 도구가 정해진 파일에서 읽으므로 그 파일들에 적어 넣는다. 다르면 board-web 의 테스트가 알린다.
import { readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";

const root = join(import.meta.dirname, "../../..");
const text = (file) => JSON.parse(readFileSync(join(root, file), "utf8"));
const packaged = text("clients/apps/board-web/localization/board-web.ko.json")["app.short_name"];
const native = text("samples/Board/godot/localization/board-live.ko.json")["app.name"];

const places = [
  ["clients/apps/board-app/capacitor.config.json", /("appName": ")[^"]*/, packaged],
  [
    "clients/apps/board-app/android/app/src/main/res/values/strings.xml",
    /(name="app_name">)[^<]*/,
    packaged,
  ],
  [
    "clients/apps/board-app/android/app/src/main/res/values/strings.xml",
    /(name="title_activity_main">)[^<]*/,
    packaged,
  ],
  [
    "clients/apps/board-app/ios/App/App/Info.plist",
    /(<key>CFBundleDisplayName<\/key>\s*<string>)[^<]*/,
    packaged,
  ],
  ["samples/Board/godot/project.godot", /(config\/name=")[^"]*/, native],
  ["samples/Board/godot/export_presets.cfg", /(package\/name=")[^"]*/, native],
];

/** 이름이 문구 파일과 다른 파일들. write 면 고친다. */
export function appNames(write = false) {
  const wrong = [];
  for (const [file, place, name] of places) {
    const path = join(root, file);
    const source = readFileSync(path, "utf8");
    if (!place.test(source)) throw new Error(`${file} 에서 이름을 적는 곳을 찾지 못했습니다.`);
    const next = source.replace(place, (_, before) => before + name);
    if (next === source) continue;
    wrong.push(file);
    if (write) writeFileSync(path, next);
  }
  return wrong;
}

if (process.argv[1] === import.meta.filename) console.log("고친 파일:", appNames(true));
