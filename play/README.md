# 더블클릭으로 샘플 게임 실행 (Windows)

파일을 더블클릭하면 서버 빌드 · 실행, 클라이언트 빌드 · 실행까지 한 번에 한다.

| 파일 | 뜨는 것 | 서버 |
| --- | --- | --- |
| `Wander 3D.cmd` · `Wander 3D (2인).cmd` | 서버 + 3D 클라이언트 1개 · 2개 | http://localhost:5090, 존 TCP 7777 |
| `Wander 2D.cmd` · `Wander 2D (2인).cmd` | 서버 + 2D 클라이언트 1개 · 2개 | 3D 와 같은 서버 |
| `Chess (2인).cmd` | 서버 + 클라이언트 2개 (두 창 모두 "빠른 대전") | http://localhost:5070 |
| `Clicker.cmd` · `Clicker (2인).cmd` | 서버 + 클라이언트 1개 · 2개 | http://localhost:5080 |
| `Drop.cmd` | 서버 + 웹 브라우저 | http://localhost:5095 |
| `Board.cmd` · `Board (4인).cmd` | 서버 + 웹 브라우저 탭 1개 · 서로 다른 계정의 탭 4개 | http://localhost:5230 |
| `Board Live.cmd` · `Board Live (2인).cmd` | 같은 서버 + 전용 앱(Godot) 창 1개 · 2개 — 같은 게임 | http://localhost:5230 |
| `Cook.cmd` | 웹 브라우저 (서버 없이 혼자 하기, 끝낼 때는 실행 창을 닫는다) | http://localhost:5240 |
| `Wander 3D Online.cmd` · `Wander 2D Online.cmd` · `Chess Online.cmd` · `Clicker Online.cmd` · `Board Live Online.cmd` | 클라이언트 창 1개, 인터넷 서버에 접속 (이 PC 에는 서버를 띄우지 않는다) | https://games.neo.pe.kr |

- **끝내기**: 게임 창을 모두 닫으면 서버도 저장하고 꺼진다. Drop · Board 는 실행 창에서 Enter.
- **서버 로그**: 작업 표시줄에 최소화된 서버 창.
- **코드를 고친 뒤**: 게임 창을 모두 닫고 다시 더블클릭하면 새로 빌드한다. 서버가 떠 있는 동안에는 그 서버를 그대로 쓴다.
- **같이 켜기**: Wander 3D 와 2D 를 함께 켜면 같은 서버에 들어간다. 이미 켠 게임을 또 더블클릭하면 다음 계정(player2 …)으로 창이 더 뜬다.
- **포트**: 다른 프로그램이 쓰고 있으면 100 을 더한 포트로 띄운다 (실행 창에 표시).
- 처음 실행은 빌드 때문에 1~3분 걸릴 수 있다.

필요한 것: .NET SDK, Godot 4.7 .NET 판 (`winget install GodotEngine.GodotEngine.Mono`, 다른 곳에 있으면 환경 변수 `GODOT` 에 실행 파일 경로).
Board 는 Godot 대신 Node 22 이상이 필요하다 (웹은 켤 때마다 알아서 빌드한다).
Cook 은 Node 22 이상만 있으면 된다.
Drop 은 웹 빌드(`samples/Drop/cocos/build/web-desktop`)가 있어야 한다. 클라이언트 코드를 고치면 [samples/Drop/README.md](../samples/Drop/README.md) 의 방법으로 다시 빌드한다.

게임을 더하려면 `run.ps1` 의 `$games` 에 한 줄, `.cmd` 파일 하나.
