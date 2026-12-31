# Neo Board — 샘플 보드게임 18종과 뽑기 2종

접속한 사람이 게임을 골라 세션을 만들고, 다른 사람이 목록에서 골라 들어와 함께 두는 서버 · 웹 게임이다. 판정은 모두 서버가 한다.

| 게임 | 인원 | 방식 |
| --- | --- | --- |
| 숫자 타일 러미 | 2~4 | 숫자 타일을 묶음 · 연속으로 내려놓고 바닥을 재배치해 먼저 비운다 |
| 과일 종치기 | 2~6 | (실시간) 같은 과일이 정확히 5개 보이면 먼저 종을 친다 |
| 보석 상인 | 2~4 | 보석으로 카드를 사고, 카드로 더 비싼 카드를 산다. 15점 |
| 비밀 코드 | 2~4 | 상대가 숨긴 타일의 숫자를 추리한다 |
| 컬러 원카드 | 2~10 | 색이나 숫자를 맞춰 손패를 먼저 비운다 |
| 빙글 비행기 | 2~4 | (실시간) 돌아오는 비행기를 튕겨 코인을 지킨다 |
| 벌레 몰이 | 2~4 | (실시간) 식기를 돌려 벌레를 내 함정으로 몬다 |
| 주사위 카지노 | 2~5 | 주사위를 카지노에 걸어 지폐를 차지한다. 동수면 둘 다 빈손 |
| 황야의 결투 | 4~7 | 정체를 숨기고 싸우는 카드 게임 |
| 성과 길 | 2~5 | 타일을 이어 도시 · 길 · 수도원을 완성한다 |
| 체스 | 2 | 승격 · 캐슬링 · 앙파상까지. 세 번 같은 모양 · 50수 · 기물 부족은 비긴다 |
| 장기 | 2 | 상차림을 고르고 둔다. 빅장에서 쉬거나 둘 다 쉬면 점수로 가린다 |
| 바둑 | 2 | 9 · 13 · 19줄. 둘 다 쉬면 죽은 돌을 표시하고 집을 센다 (덤 6집 반) |
| 스도쿠 | 1~6 | 혼자 풀거나 같은 문제를 겨룬다. 난이도 셋, 답은 늘 하나 |
| 주차장 탈출 | 1~6 | 막힌 차를 밀어 내 차를 내보낸다. 혼자 풀거나 같은 문제 셋을 겨룬다 |
| 세계 땅부자 | 2~4 | 주사위로 세계를 돌며 땅을 사고 건물을 올려 통행료를 받는다. 20바퀴 |
| 섬마을 만들기 | 2~4 | 자원을 모으고 바꾸며 길 · 마을 · 읍내를 늘린다. 10점 |
| 모퉁이 블록 | 2~4 | 내 색끼리 모퉁이만 닿게 조각을 놓아 가장 많은 칸을 채운다 |
| 핀볼 제비뽑기 | 1~10 | (뽑기) 공들이 엎치락뒤치락 경주한다. 먼저 또는 늦게 들어온 공이 뽑힌다 |
| 사다리 타기 | 1~10 | (뽑기) 이름과 결과를 적고 사다리를 타고 내려간다 |

자세한 규칙은 게임 안의 "규칙" 에 있다.

뽑기 두 가지는 혼자서도 할 수 있다: 이름을 여럿 적고 폰 한 대로 뽑는다. 결과는 서버가 정해 모든 화면이 같고, 모두의 확률이 같다. 핀볼은 공의 움직임을 서버가 끝까지 계산한 뒤 어느 공이 누구 것인지를 따로 제비로 정하고(출발 자리의 유불리가 없다. 그래서 여러 판을 미리 굴려 역전이 많은 판을 골라도, 뒤처진 공을 로켓으로 도와도 확률은 그대로다), 사다리는 아래 결과의 자리를 고르게 섞는다.

체스 · 장기 · 바둑은 언제든 기권할 수 있고, 체스와 장기는 무승부를 제안할 수 있다. 스도쿠와 주차장 탈출은 혼자서도 바로 시작하며, 혼자일 때만 힌트가 있다.

## 실행

Windows 에서는 [`play/Board.cmd`](../../play/README.md) 를 더블클릭하면 된다 (`Board (4인).cmd` 는 서로 다른 계정의 탭 4개). 명령줄에서는:

```powershell
# 웹을 빌드하고 서버를 켠다 → http://localhost:5230/app/
powershell -ExecutionPolicy Bypass -File samples/Board/start.ps1

# 같은 공유기의 폰 · 다른 PC 에서도 들어오게 (http://<이 PC 의 IP>:5230/app/)
powershell -ExecutionPolicy Bypass -File samples/Board/start.ps1 -Lan
```

구글 · 카카오 · 네이버 로그인은 서버에 키가 있을 때만 보인다 (웹 화면과 포장 앱. 앱은 폰의 브라우저에서 로그인하고 `neo-board://auth` 로 돌아온다). 환경 변수 `Neo__Identity__External__Google__ClientId` · `…__ClientSecret` (카카오는 `KakaoTalk`, 네이버는 `Naver`)로 주고, 각 개발자 콘솔에 `https://<주소>/signin-google` · `/signin-kakaotalk` · `/signin-naver` 를 등록한다. 손님이 로그인하면 쓰던 아이디가 그대로 남는다.

.NET SDK 와 Node 22 이상이 필요하다. 혼자 여러 명으로 시험하려면 탭마다 `http://localhost:5230/app/?profile=a`, `?profile=b` 처럼 다른 이름으로 연다 (이름마다 다른 게스트 계정).
화면을 고칠 때는 서버를 켜 두고 `clients` 에서 `npm run dev -w @neo/board-web` (http://localhost:5176/app/).

서버에 올릴 이미지는 저장소 루트에서 만든다 (x64 · ARM). 공개된 샘플 서명 키로는 켜지지 않으므로 `Neo__Jwt__SigningKey` 를 주고, HTTPS 프록시 뒤에 둔다.

```powershell
docker build -f samples/Board/Dockerfile -t neo-board-games .
```

## 화면 테마

`Neo.Board.Server/appsettings.json` 의 `Neo:Theme:Name` 이 정한다. 기본은 `gallery` 이고,
`play` · `studio` · `neon-rain` · `day` · `night` 나 이 게임의 처음 모습인 `toy`(하늘 배경, 두툼한 버튼)로 바꾸고 새로고침하면 배경 · 창 · 버튼 · 글자가 바뀐다 (게임 그림은 그대로).
테마를 더하는 방법은 [ARCHITECTURE.md §6.7](../../docs/ARCHITECTURE.md). Godot 앱은 이 설정을 따르지 않는다.

## 폰 앱

세 가지 모두 같은 서버에 붙고, 같은 세션에서 함께 할 수 있다.

| | 무엇 | 게임 | 받는 곳 |
| --- | --- | --- | --- |
| 설치하는 웹앱 | 브라우저에서 "앱으로 설치" (아이폰은 공유 → 홈 화면에 추가). 폰에서는 서버가 **https** 여야 한다 | 20종 | 서버 주소 `/app/` |
| 포장 앱 (`clients/apps/board-app`) | 웹 화면을 Capacitor 로 감싼 Android · iOS 앱 | 20종 | GitHub Actions "Board apps" 의 `neo-board-android` |
| 전용 앱 (`samples/Board/godot`) | Godot 으로 따로 만든 Android · Windows 앱. 3D 비행기, 소리, 진동 | 20종 | `neo-board-live-android` · `neo-board-live-windows` |

### 서버 주소: config.json

```json
{ "server": "http://192.168.0.10:5230" }
```

앱은 기기의 파일을 먼저 읽고, 비었으면 앱에 담긴 기본값을, 그것도 비었으면 화면에서 묻는다. 화면에서 바꾸면 기기의 파일에 저장한다. 파일을 고쳤으면 앱을 껐다 켠다.

| 앱 | 기기의 파일 | 앱에 담을 기본값 (빌드 전에 고친다) |
| --- | --- | --- |
| 포장 앱 | Android `Android/data/com.neoletsgitit.neoboard/files/config.json` · iOS 파일 앱의 "네오 보드" 폴더 | `clients/apps/board-app/config.json` |
| 전용 앱 | Android `Android/data/com.neoletsgitit.neoboardlive/files/config.json` · Windows 실행 파일 옆 `config.json` | `samples/Board/godot/config.json` |

요즘 안드로이드의 파일 앱은 `Android/data` 를 잘 보여 주지 않는다. PC 에 USB 로 이으면 보이고, 앱 안의 "서버 바꾸기" 로도 같은 파일이 바뀐다.

### 빌드

`.github/workflows/board-apps.yml` 이 앱을 빌드하고 에뮬레이터 · 시뮬레이터에서 실제 서버에 붙여 확인한다. Actions 에서 직접 실행하며 `server` 에 `https://…` 를 적으면 그 주소를 담은 포장 앱(`neo-board-android-server`)도 만든다 — 옛 앱 위에 덮어 깔면 기기에 남은 주소를 한 번 비우고 새 주소로 붙는다. APK 는 디버그 서명이라 폰에 바로 깔 수 있지만 스토어에는 올릴 수 없다. iOS 는 시뮬레이터용만 만든다 (기기에 넣으려면 Mac 과 Apple 계정이 필요하다).

- 포장 앱: `clients/apps/board-app` 에서 `npm run sync` 뒤 `android` 를 Android Studio 로, `ios/App/App.xcodeproj` 를 Xcode 로 연다. 아이콘은 `clients/apps/board-web` 에서 `node art-export.mjs`, `node icons.mjs` 로 만든다.
- 전용 앱: PC 에서 바로 해 보려면 `play/Board Live.cmd`. 내보내기 설정은 `export_presets.cfg`.
- 안드로이드 `targetSdk` 는 36 이다. 37 부터는 집 안 주소에 붙을 때 권한 창(ACCESS_LOCAL_NETWORK)이 필요하다.

## 세션

- **만들기**: 게임 · 제목 · 참여 방식 · 최대 인원(게임의 최소~최대 안)을 고른다. 최소 인원이 모이면 방장이 시작한다.
- **참여 방식**: 아무나(공개) · 비밀번호 · 아이디 초대. 초대는 만들 때나 대기실에서 하고, 받은 사람에게 바로 알림이 뜬다. 비밀번호는 해시로만 둔다.
- **목록**: 들어갈 수 없는 세션은 이유(정원 · 시작함 · 초대 필요)를 보여 준다.
- **끊김**: 15초 넘게 끊기거나 나가면 컴퓨터가 대신 두고, 돌아오면 이어 받는다. 모두 5분 동안 없으면 세션을 닫는다. 차례마다 제한 시간이 있다.
- **저장**: 진행 중인 판을 1초마다 DB 에 남겨 서버를 다시 켜도 이어 한다 (갑자기 꺼지면 마지막 1초는 잃을 수 있다).

## 코드 둘러보기

```
samples/Board/
├─ Neo.Board.Games/     # 규칙만 (서버 · DB 를 모른다). 게임 하나가 파일 하나
├─ Neo.Board.Server/    # ASP.NET Core: 세션(Room*), API 와 허브(BoardApi), 아이디(Profiles)
├─ godot/               # 전용 앱 (Godot 4 .NET)
└─ smoke/               # 앱을 실제로 눌러 보는 확인 스크립트
clients/apps/board-web  # React 화면. src/games/ 에 게임마다 하나
clients/apps/board-app  # 그 화면을 감싼 Android · iOS 앱
tests/Samples/Neo.Board.Tests
```

- 게임 추가: `BoardGame<TState>` 를 상속해 `Setup` · `Play` · `Auto` · `Turn` · `Show` 를 쓰고 `GameCatalog` 에 넣은 뒤, 화면을 `src/games/` 에 만들고 규칙 글을 서버의 `board.ko.json` 에 `rules.<게임>.<번호>` 로 넣는다. 전용 앱에는 `godot/` 에 `TableView` 를 상속한 화면을 만들어 `GameView.Views` 에, 그림은 `GameArt.cs` 에 넣는다.
- 그림: 웹과 전용 앱이 `clients/apps/board-web/src/art.ts` 의 SVG 를 함께 쓴다 (모두 직접 그린 것). 고친 뒤 `node art-export.mjs` 를 돌리면 전용 앱의 `godot/art.json` 과 앱 아이콘 원본이 바뀐다. 글꼴은 주아(SIL OFL 1.1, 라이선스는 글꼴 옆 `OFL-Jua.txt`).
- 숨은 정보(남의 손패 등)는 `Show` 가 사람마다 다르게 만들어 보낸다. 웹에 오지 않으니 개발자 도구로도 볼 수 없다.
- 주차장 탈출의 문제는 미리 만들어 둔 `Neo.Board.Games/parking-puzzles.txt`(난이도마다 120개, 적힌 수가 가장 짧은 답)에서 뽑는다. 다시 만들려면 환경 변수 `NEO_PARKING_OUT` 에 파일 경로를 주고 `ParkingPuzzleTests` 를 Release 로 돌린다.
- 시간, 점수, 가격은 `Neo.Board.Games/rules.json` 하나에 게임별로 있다. 고친 뒤 서버를 다시 빌드한다. 서비스 중이면 설정 폴더의 `board-rules.json` 에 두고 켜 둔 채로 다시 읽힐 수 있다 (docs/ARCHITECTURE.md 6.9). 진행 중인 판은 시작할 때의 값으로 끝난다. 범위를 벗어나거나 이름을 잘못 적으면 그 항목을 알리고 시작하지 않는다.
- 글은 모두 문구 파일에 있다: 게임 이름 · 규칙 설명 · 게임 기록 · 서버 안내는 `Neo.Board.Games/Localization/board.ko.json`, 웹 화면은 `clients/apps/board-web/localization/board-web.ko.json`, 전용 앱은 `godot/localization/board-live.ko.json`. 규칙 설명 속의 `{bugChase.goal}` 같은 자리는 `rules.json` 의 값으로 채워지므로 값만 고치면 설명도 바뀐다.
- 앱 이름은 웹 문구 파일의 `app.name` · `app.short_name`, 전용 앱 문구 파일의 `app.name` 이다. 설치 파일의 이름까지 바꾸려면 고친 뒤 `node clients/apps/board-app/app-names.mjs` 를 돌린다 (빠뜨리면 테스트가 알린다).
- 표시 이름은 설정 `Board:Names:<게임 id>`, 차례 제한 시간(초)은 `Board:Turns:<게임 id>`, 끊긴 사람을 기다리는 시간은 `Board:Rooms` 로 바꿀 수 있다 (서버를 다시 켜면 적용).

- 자기 화면이 따로 있는 게임은 `GameCatalog.Apart` 에 넣는다 (예: [요리 게임](../Cook/README.md)의 대전). 목록 · 세션 · 비밀번호 · 재접속은 함께 쓰지만 보드게임 화면에는 보이지 않고, 자리가 차면 바로 시작한다. 목록은 `api/board/rooms?game=<id>`, 이어 하기는 허브의 `ResumeIn`, 알림은 `board.apart`.

## 한계

- 방이 서버 메모리에 있어 서버는 한 대만 쓴다.
- 컴퓨터는 빈자리를 메우는 정도로만 둔다. 체스 · 장기 · 바둑의 연습 상대가 될 실력은 아니다. 스도쿠 · 주차장 탈출과 뽑기 말고는 혼자서 시작할 수 없다.
- 단순하게 한 규칙: 주사위 카지노에 중립 주사위가 없고, 황야의 결투의 자동 판정(술통 · 감옥 · 폭약, 쓰러질 때의 맥주)은 서버가 바로 처리하며, 보석 상인의 귀족은 조건이 되면 자동으로 온다. 장기는 같은 모양을 세 번 만들 수 없고 200수가 되면 점수로 가린다. 바둑은 바로 되따내는 패만 막는다(긴 되풀이는 막지 않는다). 섬마을 만들기의 땅과 숫자는 판마다 섞고, 60바퀴가 되면 점수로 가린다. 모퉁이 블록은 인원에 맞춰 판이 작아진다(14 · 17 · 20칸).
