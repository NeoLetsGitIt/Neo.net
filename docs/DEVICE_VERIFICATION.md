# 기기 · 플랫폼 검증 절차

게임 클라이언트 SDK(C# `Neo.Client` · `Neo.Client.Realtime`, TS `@neo/game-client`)를 **아직 확인하지 않은 플랫폼**에서 확인하는 절차다.
지금까지의 엔진 검증과 같은 방식이다. 엔진마다 검증용 시나리오 앱을 빌드해 기기에서 실행하고, PC 에서 띄운 실제 서버에 붙여 모든 항목이 `PASS` 인지 본다.

| 대상 | 상태 (이 문서 작성 시점) |
| --- | --- |
| Unity 6 Windows Standalone (Mono) · WebGL (IL2CPP) | 확인함 — 22개 항목. 월드의 TLS · UDP 는 Standalone (Mono) 에서 확인함 (ARCHITECTURE §6.5) |
| Godot 4.7.2 .NET Windows (헤드리스) | 확인함 — 19개 항목, `samples/Clicker` 29개 항목 |
| Cocos Creator 3.8.8 웹 | 확인함 — 12개 항목 |
| **Unity Standalone IL2CPP (Windows)** | 미확인 — §4 |
| **Android: Unity IL2CPP · Godot 4 .NET · Cocos 네이티브** | 미확인 — §5 |
| **iOS: Unity · Godot · Cocos** | 미확인 — §6 (Mac · Xcode · Apple 개발자 계정 필요) |

목차

1. 준비: 서버 · 네트워크
2. 시나리오 앱과 항목
3. 결과 기록
4. Unity Standalone IL2CPP (Windows)
5. Android (Unity IL2CPP · Godot · Cocos)
6. iOS (Unity · Godot · Cocos)
7. IL2CPP · AOT 주의
8. 흔한 문제

---

## 1. 준비: 서버 · 네트워크

### 1.1 서버 실행

시나리오 앱에 따라 서버를 고른다. 기기가 PC 에 붙을 수 있게 **모든 주소(0.0.0.0)** 에서 듣게 한다.

```powershell
# Heroes — Unity · Godot(19개) · Cocos 시나리오 (게스트 로그인 · 중복 접속 kick 을 켠다)
$env:Neo__Identity__Guest__Enabled="true"; $env:Neo__Realtime__DuplicateConnections="KickPrevious"
dotnet run --project src/Services/Heroes/Neo.Heroes.Web --urls http://0.0.0.0:5190
```

```powershell
# Neo Clicker — samples/Clicker Godot 시나리오 (게스트 · KickPrevious · 접속 알림은 appsettings 에 이미 켜져 있다)
dotnet run --project samples/Clicker/Neo.Clicker.Server --urls http://0.0.0.0:5080
```

- 확인: PC 브라우저에서 `http://localhost:5190/health`, `http://localhost:5080/health` 가 `Healthy`.
- 개발 환경(Development)이라 HTTPS 리디렉션이 없다. 평문 HTTP 로 받는다. 운영 설정으로 띄우면 HTTPS 로 보내므로 검증용으로는 쓰지 않는다.

### 1.2 기기에서 PC 에 닿게 하기

| 방법 | 서버 주소 (앱에 넣는 값) | 언제 |
| --- | --- | --- |
| 같은 Wi-Fi | `http://<PC 의 LAN IP>:5190` | 실기기 기본. PC IP 는 `ipconfig` 의 IPv4 주소 (예: 192.168.0.10) |
| `adb reverse` (Android, USB) | `http://127.0.0.1:5190` | 같은 네트워크가 아니거나 방화벽을 열 수 없을 때. `adb reverse tcp:5190 tcp:5190` |
| Android 에뮬레이터 | `http://10.0.2.2:5190` | 에뮬레이터에서 10.0.2.2 는 PC 의 localhost |
| iOS 시뮬레이터 | `http://localhost:5190` | 시뮬레이터는 Mac 의 네트워크를 그대로 쓴다 (서버는 Mac 에서 띄운다) |

### 1.3 Windows 방화벽 (같은 Wi-Fi 일 때)

관리자 PowerShell 에서 개발용 포트를 **개인(Private) 네트워크에만** 연다. 검증이 끝나면 지운다.

```powershell
New-NetFirewallRule -DisplayName "Neo dev 5190" -Direction Inbound -Protocol TCP -LocalPort 5190 -Action Allow -Profile Private
New-NetFirewallRule -DisplayName "Neo dev 5080" -Direction Inbound -Protocol TCP -LocalPort 5080 -Action Allow -Profile Private
```

```powershell
Remove-NetFirewallRule -DisplayName "Neo dev 5190","Neo dev 5080"
```

- Wi-Fi 가 "공용(Public)" 네트워크로 잡혀 있으면 위 규칙이 적용되지 않는다. 설정 → 네트워크 → Wi-Fi 속성에서 "개인"으로 바꾼다.
- 기기 브라우저에서 `http://<PC IP>:5190/health` 가 열리면 네트워크는 준비된 것이다.

### 1.4 평문 HTTP 허용 (개발 빌드만)

모바일 OS 는 기본으로 평문 HTTP 를 막는다. **검증 빌드에서만** 예외를 두고, 출시 빌드는 HTTPS 를 쓴다.

| OS | 막는 곳 | 검증 빌드 설정 |
| --- | --- | --- |
| Android 9+ | Java 네트워크 스택 (`HttpURLConnection` 등). 엔진이 자체 소켓으로 보내면 적용되지 않는다 | `AndroidManifest.xml` 의 `<application android:usesCleartextTraffic="true">` 또는 `network_security_config` 로 PC IP 만 허용 — 엔진별 방법은 §5 |
| iOS | ATS (App Transport Security) | `Info.plist` 에 `NSAppTransportSecurity` → `NSAllowsLocalNetworking = YES` (LAN · localhost), 그래도 막히면 `NSExceptionDomains` 에 PC IP. LAN 에 붙으려면 `NSLocalNetworkUsageDescription` 도 넣는다 (iOS 14+ 로컬 네트워크 권한 창) |

평문을 열지 않으려면 PC 에 개발 인증서로 HTTPS 를 띄우고(`dotnet dev-certs https`) 그 인증서를 기기에 신뢰시켜야 한다. 기기마다 신뢰 등록이 번거로우므로 검증에는 평문 예외를 권한다.

---

## 2. 시나리오 앱과 항목

### 2.1 저장소에 있는 것

| 앱 | 경로 | 서버 | 서버 주소 지정 | 결과 출력 |
| --- | --- | --- | --- | --- |
| Neo Clicker (Godot 4 .NET) | `samples/Clicker/godot` | Clicker `:5080` | 실행 인자 `-- --scenario --server=http://<주소>:5080` (없으면 `http://localhost:5080/`) | `[PASS] …` · `[FAIL] …` 줄과 마지막 `[RESULT] n passed, m failed` (`GD.Print` — Android 는 logcat 태그 `godot`). 데스크톱은 종료 코드 0 = 모두 통과 |

Clicker 시나리오 29개 항목 (`samples/Clicker/godot/Scenario.cs`):

| # | 항목 |
| --- | --- |
| 1-4 | 게스트 로그인 · 내 정보 / 허브 연결 / 접속자 목록에 내가 있다 / 접속자 수 (SDK Presence) |
| 5-10 | 다른 플레이어 접속 / 접속 알림 (neo.presence) / 접속자 목록에 다른 플레이어 / 접속자 수 2 이상 / 퇴장 알림 / 퇴장한 플레이어는 목록에서 빠짐 |
| 11-17 | 상점 목록 / 클릭 묶음 1 · 2 · 3 / 골드 30 / 같은 묶음 재전송은 반영하지 않음 / 실시간 활동 알림 (클릭 3번) |
| 18-19 | 몰린 클릭 — 성공 아니면 429 뿐 / 요청 제한 429 + Retry-After |
| 20-25 | 칼 사기 / 같은 멱등 키로 다시 사기 / 지갑 (SDK Economy) / 왕관 잔액 부족 — shortfall / 실시간 활동 알림 (구매) / 원장 기록 |
| 26-29 | 같은 기기 자격 → 같은 게스트 계정 / 두 번째 연결 / 앞 연결이 kick (duplicate) / 실시간 콜백이 메인 스레드에서 실행됨 |

### 2.2 저장소 밖에 만들어 썼던 것 — 다시 만들 때의 기준

Unity · Cocos · Godot(Heroes) 검증 앱은 검증할 때 저장소 밖 임시 프로젝트로 만들었다. 저장소에는 없다.
아래 항목대로 다시 만들거나, 저장소에 시나리오 앱을 두는 작업을 따로 한다 (권장 — 다음 검증부터 같은 앱을 쓴다).

공통 규칙:
- 시작하면 바로 항목을 차례로 돌리고, 항목마다 `PASS`/`FAIL` 한 줄을 로그로 남긴다. 마지막에 요약 한 줄을 남긴다 (Unity: `UNITY_CHECK_OK` 또는 `UNITY_CHECK_FAILED <실패 목록>`).
- 매번 새 이메일(`unity-<guid>@neo.test`)과 새 저장소 키를 써서 이전 실행의 영향을 받지 않는다.
- 서버 주소: Unity 는 실행 인자 `-neoUrl http://…` (없으면 `http://localhost:5190`), Cocos 는 코드의 `baseUrl`.
- 토큰 만료 뒤 자동 갱신은 서버를 기다리지 않고 클라이언트 시계를 앞당겨(`NeoClientOptions.UtcNow`) 확인한다.

Unity 22개 항목 (Heroes — 당시 로그의 확인 줄 수. 예전 문서의 "23개"는 이 문서를 쓰며 22개로 바로잡았다):

| # | 항목 |
| --- | --- |
| 1-4 | 가입 / 로그인 / SignedIn 이벤트가 메인 스레드에서 / PlayerPrefsTokenStore 에 저장 |
| 5-8 | 만료 뒤 me (자동 갱신) / 갱신 횟수 1 이상 / PlayerPrefs 토큰으로 RestoreAsync / 복원한 세션으로 me |
| 9-11 | 게스트 로그인 / PlayerPrefsDeviceCredentialStore 에 저장 / 같은 기기 → 같은 게스트 계정 |
| 12-17 | 허브 연결 / 만화 목록 (생성 API) / 영웅 등록 / heroes.registered 푸시 받음 / 푸시 콜백이 메인 스레드에서 / StateChanged 가 메인 스레드에서 |
| 18-21 | 두 번째 기기 연결 / neo.kicked → Kicked 이벤트 / Kicked 가 메인 스레드에서 / WasKicked |
| 22 | 로그아웃 → SessionEnded · 토큰 삭제 |

Godot(Heroes) 19개 항목: Unity 와 같은 흐름에서 저장소가 `FileTokenStore` · `FileDeviceCredentialStore`(`user://` 파일)이고, 만화 목록이 없고, kick 세 항목이 "neo.kicked → Kicked (메인 스레드)" 하나로 묶인 것. 모바일 Godot 은 Clicker 시나리오(§2.1)로 대신해도 된다.

Cocos 12개 항목 (Heroes, `@neo/game-client`):

| # | 항목 |
| --- | --- |
| 1-3 | 기기 이름 (`Cocos …`) / 가입 / 로그인 |
| 4-6 | `sys.localStorage` 에 토큰 저장 / 새 클라이언트가 `sys.localStorage` 로 복원 / 복원한 세션으로 me |
| 7-9 | 허브 연결 (네이티브는 `webSocketsOnly: true`) / 영웅 등록 / heroes.registered 푸시 |
| 10-12 | 게스트 로그인 / `sys.localStorage` 에 기기 자격 증명 / 같은 기기 → 같은 게스트 계정 |

---

## 3. 결과 기록

검증 한 번마다 아래 표에 한 줄을 남긴다. `ARCHITECTURE.md` §13 과 각 어댑터 README 의 "엔진 검증" 줄도 함께 고친다.

| 날짜 | 대상 | 기기 · OS | 엔진 · 버전 | 빌드 설정 | 서버 · 커밋 | 결과 | 비고 |
| --- | --- | --- | --- | --- | --- | --- | --- |
| 2026-12-__ | Android · Unity IL2CPP | (기기 모델) · Android (버전) | Unity 6000.0.64f1 | IL2CPP · ARM64 · Stripping Minimal | Heroes · (커밋) | 22/22 | — |

체크리스트 (대상별로 복사해 쓴다):

| 대상 | 빌드 성공 | 설치 · 실행 | 서버 연결 | 모든 항목 PASS | Stripping High (Unity) | 기록 · 문서 반영 |
| --- | --- | --- | --- | --- | --- | --- |
| Unity Standalone IL2CPP (Windows) | ☐ | ☐ | ☐ | ☐ (22) | ☐ | ☐ |
| Android · Unity IL2CPP | ☐ | ☐ | ☐ | ☐ (22) | ☐ | ☐ |
| Android · Godot 4 .NET (Clicker) | ☐ | ☐ | ☐ | ☐ (29) | — | ☐ |
| Android · Cocos 네이티브 | ☐ | ☐ | ☐ | ☐ (12) | — | ☐ |
| iOS · Unity | ☐ | ☐ | ☐ | ☐ (22) | ☐ | ☐ |
| iOS · Godot 4 .NET (Clicker) | ☐ | ☐ | ☐ | ☐ (29) | — | ☐ |
| iOS · Cocos 네이티브 | ☐ | ☐ | ☐ | ☐ (12) | — | ☐ |

통과 기준:
- 모든 항목이 `PASS` 이고 요약 줄이 성공이다 (Clicker: `[RESULT] 29 passed, 0 failed`, Unity: `UNITY_CHECK_OK`).
- 앱을 껐다 켜도 같은 결과다 (두 번 실행). 두 번째 실행은 저장된 토큰 · 기기 자격이 남아 있는 상태라 복원 경로를 한 번 더 지난다.
- 실패가 있으면 로그 전체를 남기고, 원인을 고치기 전에는 "확인함"으로 적지 않는다.

---

## 4. Unity Standalone IL2CPP (Windows)

지금 Windows PC 만으로 할 수 있다. 모바일 IL2CPP 와 같은 코드 제거 · AOT 경로를 먼저 확인하는 의미가 있다.

**도구**
- Unity 6 (6000.0.64f1 에서 Mono · WebGL 을 확인했다), Unity Hub 에서 모듈 **Windows Build Support (IL2CPP)** 추가.
- Visual Studio 2022 + 워크로드 **"C++를 사용한 데스크톱 개발"** (IL2CPP 가 C++ 로 바꾼 코드를 MSVC 로 컴파일한다).

**프로젝트 설정**
1. 패키지: `./scripts/pack-unity.ps1` 로 `clients/unity/com.neoletsgitit.client/Plugins` 를 채우고, 시나리오 프로젝트의 Package Manager → Add package from disk 로 `package.json` 을 넣는다 (`clients/unity/com.neoletsgitit.client/README.md` 설치 절).
2. Edit → Project Settings → Player → Other Settings:
   - Scripting Backend: **IL2CPP**
   - Api Compatibility Level: .NET Standard 2.1
   - Managed Stripping Level: 먼저 **Minimal**, 통과하면 **High** 로 한 번 더 (§7).
3. `Assets/link.xml` 에 시나리오 · 게임 DTO 어셈블리를 보존한다: `<linker><assembly fullname="Assembly-CSharp" preserve="all" /></linker>`.

**빌드**
- 메뉴: File → Build Profiles → Windows → Build (출력 폴더 예: `Builds/Win64-IL2CPP`).
- 명령줄: 에디터 스크립트에 `BuildPipeline.BuildPlayer` 를 부르는 정적 메서드를 두고

```powershell
& "C:\Program Files\Unity\Hub\Editor\6000.0.64f1\Editor\Unity.exe" -batchmode -quit -projectPath <시나리오 프로젝트> -buildTarget Win64 -executeMethod NeoBuild.WindowsIl2Cpp -logFile build.log
```

```csharp
// Assets/Editor/NeoBuild.cs (예)
public static class NeoBuild
{
    public static void WindowsIl2Cpp()
    {
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Standalone, ScriptingImplementation.IL2CPP);
        var report = BuildPipeline.BuildPlayer(new[] { "Assets/Main.unity" }, "Builds/Win64-IL2CPP/NeoCheck.exe", BuildTarget.StandaloneWindows64, BuildOptions.None);
        EditorApplication.Exit(report.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded ? 0 : 1);
    }
}
```

**실행 · 로그**

```powershell
.\Builds\Win64-IL2CPP\NeoCheck.exe -batchmode -nographics -neoUrl http://localhost:5190 -logFile run.log
Select-String -Path run.log -Pattern "neo-check|UNITY_CHECK"
```

종료 코드 0 이고 로그에 `UNITY_CHECK_OK` 면 통과다.

---

## 5. Android

공통 준비:
- Android 기기: 설정 → 휴대전화 정보 → 빌드 번호 7번 눌러 개발자 옵션 → **USB 디버깅** 켜기. PC 에 연결하면 기기에 뜨는 "USB 디버깅 허용"을 승인한다.
- `adb devices` 에 기기가 `device` 로 보이면 준비된 것이다 (`unauthorized` 면 기기 화면의 승인 창을 확인).
- 에뮬레이터: Android Studio → Device Manager 에서 x86_64 이미지(API 34+)를 만든다. 서버 주소는 `http://10.0.2.2:<포트>`. ARM 전용 빌드(ARM64 만)는 에뮬레이터에서 돌지 않으므로 x86_64 를 함께 넣거나 실기기를 쓴다.
- 로그: `adb logcat -c` 로 비운 뒤 실행하고 `adb logcat` 을 걸러 본다 (아래 엔진별 태그).
- USB 로 붙이고 방화벽을 열지 않으려면: `adb reverse tcp:5190 tcp:5190` (또는 5080) 후 앱의 서버 주소를 `http://127.0.0.1:<포트>`.

### 5.1 Unity (IL2CPP)

**도구**: Unity Hub → 해당 에디터 → Add modules → **Android Build Support** (하위의 OpenJDK, Android SDK & NDK Tools 함께). 따로 깐 SDK 를 쓰려면 Preferences → External Tools 에서 경로를 바꾼다 — Unity 가 요구하는 NDK 버전과 맞아야 한다.

**프로젝트 설정** (Project Settings → Player → Android 탭)
- Other Settings → Identification: Package Name (예: `com.neoletsgitit.neocheck`), Minimum API Level 은 Unity 6 기본값.
- Configuration: Scripting Backend **IL2CPP**, Target Architectures **ARM64** (에뮬레이터용이면 x86_64 도), Managed Stripping Level Minimal → High (§7).
- **Internet Access: Require** — SDK 는 `HttpClient` 를 써서 Unity 가 네트워크 사용을 자동으로 알아채지 못할 수 있다. 이 설정이 없으면 INTERNET 권한이 빠진다.
- 평문 HTTP: Other Settings → **Allow downloads over HTTP** 를 "Allowed in development builds" 로 두고 Development Build 로 빌드한다. SDK 의 `HttpClient` 는 Unity(Mono 계열)의 관리 소켓으로 보내 Android 의 cleartext 정책을 거치지 않을 수 있지만, 막히는 경우(로그에 `Cleartext HTTP traffic … not permitted`)에는 `Assets/Plugins/Android/AndroidManifest.xml`(Publishing Settings → Custom Main Manifest)에 `android:usesCleartextTraffic="true"` 를 넣는다.
- `Assets/link.xml` (§4 와 같다).

**빌드 · 설치**
- 메뉴: File → Build Profiles → Android → Switch Platform → (Development Build 체크) → **Build And Run** (연결된 기기에 설치 · 실행까지).
- 명령줄: `-buildTarget Android -executeMethod NeoBuild.Android` (§4 의 예에서 `BuildTarget.Android`, 출력 `Builds/neocheck.apk`), 설치는

```powershell
adb install -r Builds\neocheck.apk
```

**서버 주소 · 실행**: Unity Android 는 인텐트의 `unity` 값을 명령줄 인자로 받는다.

```powershell
adb shell am start -n com.neoletsgitit.neocheck/com.unity3d.player.UnityPlayerGameActivity -e unity "-neoUrl http://192.168.0.10:5190"
```

(액티비티 이름은 Unity 6 기본 GameActivity 기준이다. 예전 Activity 템플릿이면 `com.unity3d.player.UnityPlayerActivity`. 인자가 전달되지 않으면 시나리오 코드의 기본 주소를 PC IP 로 바꿔 빌드한다.)

**로그**

```powershell
adb logcat -s Unity | Select-String "neo-check|UNITY_CHECK"
```

모바일에서는 `Application.Quit` 의 종료 코드를 볼 수 없으므로 `UNITY_CHECK_OK` 줄로 판정한다.

### 5.2 Godot 4 .NET (Neo Clicker)

Godot 4 의 C# Android 내보내기는 Godot 4.2 부터 지원하고, 엔진 문서상 아직 실험 단계다. 내보내기 실패 자체도 결과로 기록한다.

**도구**
- Godot 4.7.2 **.NET** 에디터, .NET 8 SDK 이상.
- 내보내기 템플릿: Editor → Manage Export Templates → Download and Install (에디터와 같은 버전 · .NET 판).
- JDK 17, Android SDK (platform-tools, build-tools, 플랫폼 API 34 이상, cmdline-tools). Android Studio 를 깔면 SDK 가 함께 온다.
- Editor → Editor Settings → Export → Android: **Java SDK Path**, **Android SDK Path**. 디버그 키스토어는 Godot 가 처음 내보낼 때 만든다 (없으면 같은 화면에서 지정).

**프로젝트 설정** (`samples/Clicker/godot` 을 Godot 로 연다 — 처음 열 때 C# 빌드가 돈다)
1. Project → Export → Add… → **Android** 프리셋 추가 (만들어진 `export_presets.cfg` 는 저장소에 넣지 않는다 — 키스토어 경로가 들어간다).
2. Options:
   - Package → Unique Name: `com.neoletsgitit.neoclicker`
   - Architectures: arm64-v8a (에뮬레이터면 x86_64 도)
   - Permissions: **Internet** 체크
   - Command Line → Extra Args: `-- --scenario --server=http://192.168.0.10:5080` (시나리오 모드와 서버 주소. `OS.GetCmdlineUserArgs()` 가 `--` 뒤를 읽는다)
3. 평문 HTTP 가 막히면(logcat 에 cleartext 문구, 모든 HTTP 항목이 network_error): Gradle Build 를 켜고(Project → Install Android Build Template, 프리셋의 Gradle Build → Use Gradle Build) `android/build/AndroidManifest.xml` 의 `<application>` 에 `android:usesCleartextTraffic="true"` 를 넣는다.
4. 실행 인자가 전달되지 않으면 `Main.cs` 의 기본 서버 주소(`http://localhost:5080/`)를 PC 주소로 바꾸고, `--scenario` 대신 시나리오를 바로 시작하도록 고친 검증 빌드를 쓴다 (`adb reverse tcp:5080 tcp:5080` 이면 localhost 그대로 된다).

**빌드 · 설치**
- 메뉴: Project → Export → Android → Export Project (Debug) → `build/neo-clicker.apk`. 또는 에디터 오른쪽 위 원격 배포(Remote Debug) 버튼으로 연결된 기기에 바로 설치 · 실행.
- 명령줄:

```powershell
godot --headless --path samples/Clicker/godot --export-debug "Android" build/neo-clicker.apk
adb install -r samples/Clicker/godot/build/neo-clicker.apk
adb shell monkey -p com.neoletsgitit.neoclicker -c android.intent.category.LAUNCHER 1
```

**로그**

```powershell
adb logcat -s godot | Select-String "\[PASS\]|\[FAIL\]|\[RESULT\]"
```

`[RESULT] 29 passed, 0 failed` 면 통과다.

### 5.3 Cocos Creator 3.8 네이티브

**도구**
- Cocos Dashboard 로 Cocos Creator 3.8.8 (웹 빌드를 확인한 버전).
- Android Studio (SDK, 플랫폼 API 34 이상), **NDK** — Cocos Creator 3.8 문서가 권하는 버전(r21 ~ r23 계열)을 SDK Manager 의 "NDK (Side by side)"로 설치한다. JDK 17 (Android Gradle Plugin 8 계열).
- Cocos Creator → Preferences → Program Manager: Android NDK · Android SDK 경로.

**프로젝트 설정**
1. 시나리오 프로젝트에 `@neo/game-client` 와 `@microsoft/signalr` 를 설치하고 `clients/cocos/assets/neo/` 의 파일을 복사한다 (`clients/cocos/README.md` §1).
2. 네이티브 주의 (`clients/cocos/README.md` §3):
   - 실시간 연결은 `new NeoRealtimeConnection(neo, path, { webSocketsOnly: sys.isNative })` — 협상(HTTP) 없이 WebSocket 으로 바로 붙는다.
   - `crypto.getRandomValues` 가 없으면 게스트 로그인이 실패한다 → `createCocosNeoClient({ randomBytes })` 에 OS 의 안전한 난수를 넣는다. `Math.random` 은 쓰지 않는다.
   - `fetch` 가 없으면 SDK 가 `XMLHttpRequest` 로 보낸다 (자동).
3. Project → Build: Platform **Android**, Game Package Name `com.neoletsgitit.neocheck`, Target API Level 34 이상, APP ABI `arm64-v8a`.
4. 평문 HTTP: Cocos 네이티브의 `XMLHttpRequest` 는 Android 에서 Java 네트워크 스택으로 보낸다 → 처음 빌드하면 생기는 `native/engine/android/app/AndroidManifest.xml` 의 `<application>` 에 `android:usesCleartextTraffic="true"` 를 넣는다 (이 폴더는 프로젝트에 남는 템플릿이다). WebSocket 은 엔진 자체 구현이라 이 정책과 상관없다.
5. 인터넷 권한: 템플릿 매니페스트에 `android.permission.INTERNET` 이 있는지 확인한다.
6. 서버 주소: 시나리오 코드의 `baseUrl` 을 PC 주소로 둔다 (`http://192.168.0.10:5190`, 에뮬레이터는 `http://10.0.2.2:5190`).

**빌드 · 설치**
- Build 패널에서 **Build** → **Make** → **Run** (연결된 기기에 설치 · 실행). 또는 `build/android/proj` 를 Android Studio 로 열어 Run.
- 명령줄 빌드 (예):

```powershell
& "<Cocos Creator 설치 경로>\CocosCreator.exe" --project <시나리오 프로젝트> --build "platform=android;debug=true"
adb install -r <시나리오 프로젝트>\build\android\publish\debug\*.apk
```

**로그**: `console.log` 는 logcat 으로 간다 (태그는 엔진 버전마다 다르다 — 텍스트로 거른다).

```powershell
adb logcat | Select-String "neo-check|PASS|FAIL"
```

---

## 6. iOS

**공통 요구 사항** — 지금 환경(Windows PC)에서는 할 수 없다.
- **Mac** (Apple Silicon 권장) 과 **Xcode** (엔진이 요구하는 버전 — Unity 6 · Godot 4.7 · Cocos 3.8 각 문서 확인).
- **Apple 개발자 계정**: 실기기 설치에는 서명이 필요하다. 무료 Apple ID 로도 7일짜리 개발 서명이 되지만 기능 제한이 있다 — 유료 Apple Developer Program 을 권한다.
- 서명 · 프로비저닝: Xcode → Settings → Accounts 에 계정 추가 → 프로젝트의 Signing & Capabilities 에서 Team 선택, **Automatically manage signing**, Bundle Identifier 를 계정에서 쓸 수 있는 고유 값으로 (예: `com.<팀>.neocheck`).
- 기기: USB 로 Mac 에 연결 → "이 컴퓨터를 신뢰" → iOS 16+ 는 설정 → 개인정보 보호 및 보안 → **개발자 모드** 켜기.
- 서버: Mac 에서 띄우거나(§1.1 과 같은 명령, .NET 10 SDK 필요), 같은 Wi-Fi 의 Windows PC 를 쓴다.
- ATS 와 로컬 네트워크 권한 (§1.4): Info.plist 에

```xml
<key>NSAppTransportSecurity</key>
<dict>
  <key>NSAllowsLocalNetworking</key><true/>
</dict>
<key>NSLocalNetworkUsageDescription</key>
<string>개발 서버에 연결해 검증합니다.</string>
```

  처음 실행할 때 "로컬 네트워크의 기기를 찾고 연결하도록 허용" 창이 뜨면 허용한다. 거절하면 모든 요청이 실패한다 (설정 → 앱에서 다시 켤 수 있다).
- 로그: Xcode 로 실행하면 디버그 콘솔에 나온다. 또는 Console.app 에서 기기를 고르고 프로세스 이름으로 거른다.
- 시뮬레이터: 서명 없이 돌릴 수 있고 서버 주소는 `http://localhost:<포트>` 다. 다만 시뮬레이터는 Mac 의 CPU 로 돌아 AOT · 코드 제거 문제를 다 드러내지 못하므로 실기기 결과를 따로 남긴다.

### 6.1 Unity

- 모듈: **iOS Build Support** (Mac 의 Unity Hub). iOS 는 항상 IL2CPP 다.
- Player → iOS: Bundle Identifier, Target minimum iOS Version 기본값, Managed Stripping Level Minimal → High, **Allow downloads over HTTP** 를 개발 빌드에서 허용. `Assets/link.xml` 은 §4 와 같다.
- File → Build Profiles → iOS → Build → 생성된 Xcode 프로젝트(`Unity-iPhone.xcodeproj`)를 연다 → Signing 설정 → Info.plist 에 위 ATS · 로컬 네트워크 키 추가 (빌드 후처리 스크립트 `PostProcessBuild` 로 넣으면 매번 손대지 않는다) → 기기 선택 → Run.
- 서버 주소: iOS 는 실행 인자를 넘기기 어렵다 → 시나리오 코드의 기본 주소를 PC/Mac 주소로 바꿔 빌드한다.
- 판정: Xcode 콘솔의 `UNITY_CHECK_OK`.

### 6.2 Godot 4 .NET

- Godot 4 의 C# iOS 내보내기는 .NET NativeAOT 로 컴파일하며, 엔진 문서상 실험 단계다. Mac 에 .NET 8 SDK 이상과 Xcode 가 필요하다.
- 내보내기 템플릿 설치 → Project → Export → **iOS** 프리셋 → App Store Team ID, Bundle Identifier 입력 → Export Project 로 Xcode 프로젝트를 만든다 → Xcode 에서 Info.plist 키 추가 · Signing → Run.
- NativeAOT 주의: 게임 DTO(`Neo.Clicker.Contracts`)를 리플렉션으로 직렬화하면 실패할 수 있다 → §7 의 소스 생성 컨텍스트를 등록하는 것이 안전하다. 실패하면 그 항목과 오류를 결과에 남긴다.
- 서버 주소 · 시나리오: iOS 내보내기에는 실행 인자 설정이 없다 → `Main.cs` 의 기본 주소와 시나리오 시작을 바꾼 검증 빌드를 쓴다 (§5.2 의 4번과 같다).
- 판정: Xcode 콘솔의 `[RESULT] 29 passed, 0 failed`.

### 6.3 Cocos Creator 네이티브

- Project → Build: Platform **iOS**, Bundle Identifier, Developer Team → Build → Make 또는 `build/ios/proj/*.xcodeproj` 를 Xcode 로 연다 → Signing → Run.
- ATS · 로컬 네트워크 키: 처음 빌드하면 생기는 `native/engine/ios/Info.plist` 에 넣는다 (프로젝트에 남는 템플릿).
- Android 와 같이 `webSocketsOnly: true`, 안전한 난수(`SecRandomCopyBytes` 를 `native.reflection` 등으로) 를 넣는다.

---

## 7. IL2CPP · AOT 주의

Unity IL2CPP(Standalone · Android · iOS)와 Godot iOS(NativeAOT)는 실행 중 코드 생성이 없고, 빌드 때 쓰지 않는 것으로 보이는 코드를 지운다.

| 항목 | 내용 |
| --- | --- |
| SDK 어셈블리 보존 | Unity 패키지의 `Runtime/link.xml` 이 SDK · SignalR 어셈블리를 지킨다. Unity 는 패키지 안의 link.xml 을 스스로 읽지 않으므로 `Editor/NeoLinkXmlProcessor`(`IUnityLinkerProcessor`)가 넘긴다 — 패키지를 Plugins 폴더에 DLL 만 복사해 쓰면 이 처리가 빠진다 |
| 게임 DTO 보존 | 게임 · 시나리오의 `Assets/link.xml` 에 `<assembly fullname="Assembly-CSharp" preserve="all" />` (DTO 가 다른 어셈블리면 그 이름). WebGL 에서 Stripping **High** 는 이것 없이 게임 DTO 직렬화가 실패했고, 넣으면 통과했다 |
| 코드 제거 수준 | Managed Stripping Level 을 **Minimal** 로 먼저 통과시키고 **High** 로 한 번 더 돌린다. 두 결과를 따로 기록한다 |
| JSON 소스 생성 | 프레임워크 DTO 는 `NeoClientJsonContext` 로 리플렉션 없이 직렬화한다. 게임 DTO 는 `JsonSerializerContext` 를 만들어 `NeoClientOptions.JsonTypeInfoResolvers` 에 넣고 `AllowReflectionSerialization = false` 로 빠진 타입을 바로 드러낸다. Unity 에서 생성기가 돌지 않으면 별도 netstandard2.1 라이브러리로 `dotnet build` 해 DLL 로 넣는다 (Unity 패키지 README IL2CPP 절) |
| 실시간 프로토콜 | JSON 만. MessagePack 은 런타임 코드 생성이 필요해 IL2CPP · NativeAOT 에서 동작하지 않는다 |
| 증상 | `MissingMethodException`, `JsonSerializationException`/빈 객체, `ExecutionEngineException: Attempting to call method … for which no ahead of time (AOT) code was generated` — 대부분 위 보존 · 소스 생성으로 해결된다 |

---

## 8. 흔한 문제

| 증상 | 원인 | 해결 |
| --- | --- | --- |
| 모든 항목이 `network_error` | 기기가 PC 에 닿지 않는다 | 기기 브라우저로 `http://<PC IP>:<포트>/health` 확인 → 서버가 `0.0.0.0` 으로 떴는지, 방화벽 규칙 · 네트워크 프로필(개인), 같은 Wi-Fi 인지 (게스트 Wi-Fi 는 기기끼리 막기도 한다). 안 되면 `adb reverse` |
| logcat 에 `Cleartext HTTP traffic to … not permitted` | Android 평문 차단 | §1.4 · 엔진별 매니페스트 `usesCleartextTraffic` |
| iOS 에서 모든 요청 실패, 콘솔에 ATS 문구 | ATS | Info.plist `NSAllowsLocalNetworking` · 로컬 네트워크 권한 허용 |
| HTTP 는 되는데 허브 연결만 실패 | WebSocket 이 막혔거나 협상 실패 | Cocos 네이티브는 `webSocketsOnly: true`. 프록시 · 공유기에서 WebSocket 차단 여부 확인. 서버 로그의 `/hubs/...` 요청 확인 |
| 허브 연결 401 | 토큰이 안 실렸다 | 로그인 뒤 연결하는지, 서버 시계와 기기 시계가 크게 다른지 (토큰 만료 판단) |
| 게스트 로그인만 실패 (Cocos 네이티브) | `crypto.getRandomValues` 없음 | `randomBytes` 를 넣는다 |
| 게스트 로그인 404 `account.guest_disabled` | 서버에서 게스트를 안 켰다 | Heroes 는 `Neo__Identity__Guest__Enabled=true` 로 띄운다 (§1.1) |
| kick 항목만 실패 | 서버 중복 접속 정책이 `Allow` | Heroes 는 `Neo__Realtime__DuplicateConnections=KickPrevious` |
| Unity Android 에서 INTERNET 권한 없음 (`SocketException: Permission denied`) | Internet Access 가 Auto | Player → Other Settings → Internet Access **Require** |
| Unity IL2CPP 빌드 실패 (Windows) | C++ 도구 없음 | Visual Studio "C++를 사용한 데스크톱 개발" |
| Godot Android 내보내기 버튼이 비활성 · 경고 | 템플릿 · SDK 경로 · 키스토어 | Export 창 아래 경고 문구대로 설정 (§5.2 도구) |
| Godot 앱이 시나리오 없이 화면만 뜬다 | 실행 인자 미전달 | Extra Args 의 `--` 확인, 안 되면 §5.2 의 4번 |
| 직렬화 오류 · 빈 객체 (IL2CPP) | 코드 제거 | §7 |
| 두 번째 실행에서 복원 항목 실패 | 앱 데이터가 지워졌거나 저장소 키가 바뀌었다 | 같은 빌드로 다시 실행했는지, OS 가 앱 데이터를 지우지 않았는지 |
