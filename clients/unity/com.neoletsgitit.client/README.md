# Neo.net Client for Unity (com.neoletsgitit.client)

> **엔진 검증: Unity 6 (6000.0.64f1)** — 이 패키지(`pack-unity.ps1` 로 채운 Plugins 포함)를 프로젝트에 넣고 batchmode 로 컴파일 · 빌드해 실제 서버에 붙였다.
> Windows Standalone(Mono) 과 WebGL(IL2CPP, Chrome) 모두에서 가입 · 로그인 · 만료 뒤 자동 갱신 · PlayerPrefs 저장과 복원 · 게스트(같은 기기 → 같은 계정) ·
> 허브 연결과 푸시 · `neo.kicked` · 메인 스레드 전달 · 로그아웃까지 22개 항목을 확인했다.
> 월드(존 서버)의 TLS · UDP 이동 채널은 Windows Standalone(Mono, 6000.0.64f1 · 6000.7.0f1)에서 확인했다. Android · iOS · Standalone IL2CPP 는 아직 확인하지 않았다.
> SDK 본체(`Neo.Client`, `Neo.Client.Realtime`)는 저장소의 통합 테스트(`tests/Framework/Neo.Client.Tests`)로도 실제 서버에 붙여 검증한다.

Neo.net 서버(Neo.Identity · Neo.Realtime)에 붙는 게임 클라이언트 SDK 의 Unity 패키지다.

| 구성                                                                              | 내용                                                                                                                                                         |
| --------------------------------------------------------------------------------- | ------------------------------------------------------------------------------------------------------------------------------------------------------------ |
| `Plugins/*.dll`                                                                   | `Neo.Client` · `Neo.Client.Realtime` · `Neo.Identity.Contracts` · `Neo.Economy.Contracts` 와 의존 DLL (netstandard2.1). `scripts/pack-unity.ps1` 이 채운다   |
| `Runtime/UnityMainThreadDispatcher`                                               | 백그라운드 콜백(HTTP 응답, 실시간 메시지)을 메인 스레드 `Update` 에서 실행                                                                                   |
| `Runtime/PlayerPrefsTokenStore`                                                   | 토큰을 PlayerPrefs 에 저장 (앱 재시작 후 자동 로그인) — 아래 보안 한계 참고                                                                                  |
| `Runtime/PlayerPrefsDeviceCredentialStore`                                        | 게스트 로그인의 기기 ID · 비밀값을 PlayerPrefs 에 저장 (로그아웃해도 남는다)                                                                                 |
| `Runtime/UnityWebRequestHandler`                                                  | WebGL 용 HTTP 처리기 (UnityWebRequest)                                                                                                                       |
| `Runtime/link.xml`                                                                | IL2CPP 코드 제거에서 SDK·SignalR 어셈블리 보존 (아래 `Editor/NeoLinkXmlProcessor` 가 UnityLinker 에 넘긴다)                                                  |
| `Editor/NeoLinkXmlProcessor`                                                      | Unity 는 패키지 안의 link.xml 을 스스로 읽지 않으므로 `IUnityLinkerProcessor` 로 `Runtime/link.xml` 을 넘긴다 (에디터 전용)                                  |
| `Runtime/Realtime/NeoRealtime`                                                    | `NeoRealtime.Create` — 플랫폼에 맞는 `INeoRealtimeConnection` (WebGL 은 브라우저 브리지, 그 밖은 SignalR .NET 클라이언트)                                    |
| `Runtime/Realtime/NeoWebGLRealtimeConnection` · `NeoRealtime.jslib`               | WebGL 실시간 — 브라우저 `@microsoft/signalr` 를 부른다. 토큰 · 갱신은 C# 세션이 맡는다                                                                       |
| `Runtime/World/NeoWorldUnity` · `NeoWebGLWorldTransport` · `NeoWorldSocket.jslib` | 월드(MMORPG 존 서버) 연결 — `new NeoWorld(neo, NeoWorldUnity.Options())`. WebGL 은 브라우저 WebSocket 브리지 · 단일 스레드 모드 · 프레임 타이머, 그 밖은 TCP |
| `Plugins/WebGL/NeoRealtimeBridge.jspre`                                           | WebGL 실시간 브리지 JS 묶음 (`clients/packages/neo-unity-webgl`). `scripts/pack-unity.ps1` 이 만든다 (Node 필요, `-SkipWebGL` 로 건너뜀)                     |

요구: Unity 2022.3 LTS 이상 (.NET Standard 2.1 API 호환성 수준).

## 설치

```powershell
./scripts/pack-unity.ps1                      # Plugins 폴더에 DLL 을 모은다 (Release, netstandard2.1)
```

Unity 의 Package Manager → **Add package from disk…** → `clients/unity/com.neoletsgitit.client/package.json`.
(또는 `Packages/manifest.json` 에 `"com.neoletsgitit.client": "file:../../Neo.net/clients/unity/com.neoletsgitit.client"`.)

프로젝트에 이미 `System.Text.Json` · `Microsoft.Bcl.AsyncInterfaces` 등이 있으면(다른 플러그인) 같은 이름의 DLL 이 겹친다. 그때는 `pack-unity.ps1 -SkipShared` 로 SDK DLL 만 넣거나 한쪽을 지운다.

## 사용

```csharp
using Neo.Client;
using Neo.Client.Realtime;
using Neo.Client.Unity;

public class GameBootstrap : MonoBehaviour
{
    private NeoClient _neo;
    private INeoRealtimeConnection _hub;

    private async void Start()
    {
        var options = new NeoClientOptions
        {
            BaseUrl = new Uri("https://api.example.com/"),
            Language = Application.systemLanguage == SystemLanguage.Korean ? "ko" : "en",
            ClientVersion = Application.version,
            DeviceName = SystemInfo.deviceModel,
            Dispatcher = UnityMainThreadDispatcher.Instance,   // 이벤트·구독 콜백이 메인 스레드에서 온다
            TokenStore = new PlayerPrefsTokenStore(),
        };
#if UNITY_WEBGL && !UNITY_EDITOR
        options.HttpMessageHandler = new UnityWebRequestHandler();
#endif
        _neo = new NeoClient(options);
        _neo.Auth.SessionEnded += reason => ShowLoginScreen();

        if (!await _neo.Auth.RestoreAsync())
        {
            var login = await _neo.Auth.LoginAsync(email, password);
            if (login.IsFailure) { ShowError(login.Error.Message); return; }   // 서버가 Accept-Language 에 맞춘 문구
        }

        var heroes = await _neo.GetAsync<HeroPage>("api/heroes?page=1");   // 만료 전·401 때 토큰 자동 갱신

        _hub = NeoRealtime.Create(_neo, "/hubs/heroes");   // WebGL 빌드는 브라우저 SignalR 브리지, 그 밖은 .NET 클라이언트
        _hub.On<HeroRegistered>("heroes.registered", m => Debug.Log(m.Name));   // 메인 스레드
        _hub.Kicked += reason => ShowMessage("다른 기기에서 로그인했습니다.");
        await _hub.StartAsync();
    }

    private async void OnDestroy()
    {
        if (_hub != null) await _hub.DisposeAsync();
        _neo?.Dispose();
    }
}
```

## 게스트 로그인 · Apple/Google 로그인

서버에서 켠다: `Neo:Identity:Guest:Enabled = true`, `Neo:Identity:External:Apple:ClientIds` · `Neo:Identity:External:Google:ClientIds` (ARCHITECTURE §5.4).

```csharp
var options = new NeoClientOptions
{
    // ...
    TokenStore = new PlayerPrefsTokenStore(),
    DeviceCredentialStore = new PlayerPrefsDeviceCredentialStore(),   // 기기 ID · 비밀값 (로그아웃해도 남는다)
};

// 1) 첫 실행: 가입 화면 없이 게스트로 시작
if (!await _neo.Auth.RestoreAsync())
    await _neo.Auth.LoginAsGuestAsync();                 // 처음이면 기기 자격 증명을 만들어 저장한 뒤 서버에 게스트 계정 생성

// 2) 진행이 쌓이면 정식 계정으로 — 사용자 ID 가 그대로라 게임 데이터가 남는다
var upgraded = await _neo.Auth.UpgradeGuestAsync(email, password);
if (upgraded.IsFailure && upgraded.Error.Code == "account.duplicate") ShowError(upgraded.Error.Message);   // 409: 이미 쓰는 이메일
```

### Sign in with Apple (iOS · macOS)

Unity 에는 Apple 로그인이 내장되어 있지 않다. 네이티브 플러그인(예: 오픈소스 _Sign in with Apple Unity Plugin_)이 돌려주는 **identity token** 을 그대로 넘긴다.
nonce 를 쓰면 원문은 서버로, 원문의 SHA-256(hex)은 Apple 요청에 넣는다 — 서버는 둘 다 받아들인다.

```csharp
var rawNonce = Guid.NewGuid().ToString("N");
var hashedNonce = Sha256Hex(rawNonce);                 // Apple 로그인 요청의 nonce 에 넣는다

// 플러그인 호출 (이름은 플러그인마다 다르다) → credential.IdentityToken (JWT 문자열, UTF-8 바이트로 오면 Encoding.UTF8.GetString)
string idToken = await AppleSignIn.LoginAsync(hashedNonce);

var result = _neo.Auth.IsSignedIn && _neo.Auth.User.IsGuest
    ? await _neo.Auth.LinkIdTokenAsync(ExternalTokenProviders.Apple, idToken, rawNonce)       // 게스트를 Apple 계정으로 승격
    : await _neo.Auth.LoginWithIdTokenAsync(ExternalTokenProviders.Apple, idToken, rawNonce,
          displayName: appleFullName);                 // Apple 은 이름·이메일을 첫 로그인 때만 준다 — 이름은 직접 넘긴다
```

- 사용자가 "이메일 가리기"를 고르면 `…@privaterelay.appleid.com` 중계 주소가 온다. 실제로 메일이 전달되므로 그대로 계정 이메일로 쓴다.
- 이메일은 첫 로그인 토큰에만 들어 있을 수 있다. 서버는 첫 로그인 때 계정을 만들고, 그 뒤에는 `sub` 로 찾으므로 이메일이 없어도 된다.

### Google Sign-In (Android · iOS)

Google Sign-In / Credential Manager 플러그인에서 **ID 토큰**을 받는다. 플러그인에 넣는 클라이언트 ID 는 Google Cloud 의 _웹 애플리케이션_ OAuth 클라이언트 ID 이고(Android 는 이것이 ID 토큰의 `aud` 가 된다), 서버의 `Neo:Identity:External:Google:ClientIds` 에 같은 값을 넣는다. iOS 전용 클라이언트 ID 로 받은 토큰이면 그 ID 도 함께 넣는다.

```csharp
string idToken = await GoogleSignIn.SignInAsync(webClientId, nonce);   // 플러그인마다 다르다
var result = await _neo.Auth.LoginWithIdTokenAsync(ExternalTokenProviders.Google, idToken, nonce);
if (result.IsFailure && result.Error.Code == ApiErrorCodes.TwoFactorRequired)
    result = await _neo.Auth.LoginWithIdTokenAsync(ExternalTokenProviders.Google, idToken, nonce, twoFactorCode: await AskCode());
```

| 응답 코드                              | 뜻                                                                                                |
| -------------------------------------- | ------------------------------------------------------------------------------------------------- |
| `account.external_token_invalid` (401) | 서명 · aud(클라이언트 ID) · 만료 · nonce 검증 실패                                                |
| `account.external_email_exists` (409)  | 같은 이메일의 계정이 이미 있다 — 자동 연결하지 않는다. 그 계정으로 로그인한 뒤 `LinkIdTokenAsync` |
| `account.guest_upgraded` (409)         | 이 기기의 게스트는 이미 승격됐다 — SDK 가 기기 자격 증명을 지운다                                 |
| `account.guest_disabled` (404)         | 서버가 게스트 로그인을 켜지 않았다                                                                |

### IL2CPP (iOS · Android · 콘솔)

- 프레임워크 DTO(로그인·토큰·회원)는 `NeoClientJsonContext`(System.Text.Json 소스 생성)로 직렬화한다 — 리플렉션이 없다.
- 게임 DTO 는 자기 소스 생성 컨텍스트를 등록한다. 등록하지 않으면 리플렉션으로 직렬화하는데, IL2CPP 에서는 코드 제거로 속성이 사라질 수 있다.
  Unity 6 WebGL 에서 확인: Managed Stripping Level **Minimal** 은 그대로 동작하고, **High** 에서는 게임 DTO 직렬화가 실패했다 — 게임의 `Assets/link.xml` 에 DTO 어셈블리(예: `<assembly fullname="Assembly-CSharp" preserve="all" />`)를 넣으면 통과했다. SDK 쪽 어셈블리는 패키지 link.xml 이 지킨다.

  ```csharp
  [JsonSerializable(typeof(HeroPage))]
  [JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
  public partial class GameJsonContext : JsonSerializerContext { }

  options.JsonTypeInfoResolvers.Add(GameJsonContext.Default);
  options.AllowReflectionSerialization = false;   // 등록 안 된 타입은 바로 예외 (빌드 전에 발견)
  ```

  Unity 에서 소스 생성기를 돌리려면 생성기 DLL 에 `RoslynAnalyzer` 라벨을 붙인다 (Unity 2022.2+). 단 System.Text.Json 10 의 생성기가 요구하는 Roslyn 버전이 Unity 의 컴파일러보다 높을 수 있다 — **미검증**. 맞지 않으면 게임 DTO 컨텍스트를 별도 netstandard2.1 클래스 라이브러리에서 `dotnet build` 로 만들어 DLL 로 넣는다.
- 실시간 연결은 JSON 프로토콜만 쓴다 (MessagePack 은 런타임 코드 생성이 필요해 IL2CPP 에서 동작하지 않는다). 서버 `Neo:Realtime:EnableMessagePack` 은 켜 둬도 된다 — 프로토콜은 클라이언트가 고른다.

## WebGL 제약

| 항목                 | 상태                                                                                                                                                                                                                                                                                                                                                                                                                                                                                |
| -------------------- | ----------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| HTTP API · 회원 세션 | `UnityWebRequestHandler` 로 동작 (브라우저 fetch). 서버는 게임 도메인에 대한 **CORS** 를 허용해야 한다                                                                                                                                                                                                                                                                                                                                                                              |
| 실시간               | `NeoRealtime.Create` 가 `NeoWebGLRealtimeConnection` 을 준다 — .NET SignalR 클라이언트(소켓 · 스레드 필요) 대신 브라우저 `@microsoft/signalr` 를 `.jslib` 로 부른다. 같은 `INeoRealtimeConnection` (상태 · 자동 재연결 · `On<T>` · `neo.kicked`). 다른 점: 허브 메서드 오류가 `HubException` 이 아니라 `InvalidOperationException`, `Transports` · `ConfigureHttpConnection` · `ConfigureBuilder` 는 쓰지 않는다. Unity 6 WebGL 빌드에서 연결 · 푸시 · kick 을 실제 서버로 확인했다 |
| 스레드               | WebGL 은 단일 스레드이고 스레드 풀이 없다. `Task.Run`·`Thread` 는 실행되지 않고, `.Result`·`.Wait()` 로 막으면 멈춘다 — 항상 `await`. 게임 코드에서 메인 스레드의 `await x.ConfigureAwait(false)` 도 x 가 나중에 끝나면 이어짐이 스레드 풀로 가 멈춘다 — Unity 코드에서는 `ConfigureAwait(false)` 를 쓰지 않는다 (SDK 안쪽은 처리기 · 저장소가 이 문제를 피한다)                                                                                                                    |
| 월드 연결            | `NeoWorldUnity.Options()` 가 `NeoWebGLWorldTransport`(브라우저 WebSocket, `NeoWorldSocket.jslib`)와 `SingleThreaded` · 프레임 타이머(`FrameDelay`)를 넣는다 — WebGL 에서는 `Task.Delay` · `CancelAfter` 도 끝나지 않는다. 존 서버가 WebSocket 주소(`Neo:World:Entry:PublicWebSocketUrl`)를 줘야 한다. Unity 6 WebGL 에서 입장 · 이동 · 서버 간 존 이동 · kick 을 샘플 서버로 확인했다                                                                                               |
| 토큰 저장            | PlayerPrefs 는 IndexedDB 에 저장된다 (브라우저 저장소 정리 시 사라짐)                                                                                                                                                                                                                                                                                                                                                                                                               |
| 시간 초과            | `NeoClientOptions.Timeout` 은 Task 타이머(`CancelAfter`)로 잰다. 브라우저 요청 자체는 취소되지 않고 끝까지 간다. WebGL 에서 시간 초과가 실제로 나는 경우는 **미검증**                                                                                                                                                                                                                                                                                                               |

## 보안 한계 — PlayerPrefsTokenStore

PlayerPrefs 는 **암호화되지 않는다** (Windows 레지스트리, macOS plist, Android SharedPreferences, WebGL IndexedDB 에 평문).
리프레시 토큰은 서버 설정 `Neo:Jwt:RefreshTokenDays`(기본 30일) 동안 유효하므로, 루팅·탈옥 기기나 PC 에서는 읽어 갈 수 있다.

- 출시 빌드에서는 iOS Keychain · Android Keystore 를 쓰는 `ITokenStore` 를 직접 구현해 바꾸기를 권한다 (메서드 3개: Load · Save · Clear).
- 서버는 회전된 리프레시 토큰이 다시 쓰이면 그 로그인의 토큰을 모두 폐기한다 — 복사된 토큰은 원래 기기와 복사본 중 한쪽이 갱신하는 순간 둘 다 끊긴다.
- 로그아웃(`LogoutAsync`)은 서버에서 토큰을 폐기하고 저장소를 지운다.
- `PlayerPrefsDeviceCredentialStore` 의 기기 비밀값도 평문이다. 읽히면 그 게스트 계정에 들어올 수 있다 — 보안 저장소 구현을 권한다. 앱을 지우면 게스트 계정을 잃으므로, 진행이 쌓이면 승격을 안내한다.
