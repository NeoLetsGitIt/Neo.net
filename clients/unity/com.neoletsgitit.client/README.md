# Neo.net Client for Unity (com.neoletsgitit.client)

> **엔진에서 미검증** — 이 패키지의 Runtime 코드(Unity 어댑터)는 아직 Unity 에디터·빌드에서 돌려 보지 않았다.
> SDK 본체(`Neo.Client`, `Neo.Client.Realtime`)는 저장소의 통합 테스트(`tests/Framework/Neo.Client.Tests`)로 실제 서버에 붙여 검증했다.

Neo.net 서버(Neo.Identity · Neo.Realtime)에 붙는 게임 클라이언트 SDK 의 Unity 패키지다.

| 구성 | 내용 |
|---|---|
| `Plugins/*.dll` | `Neo.Client` · `Neo.Client.Realtime` · `Neo.Identity.Contracts` 와 의존 DLL (netstandard2.1). `scripts/pack-unity.ps1` 이 채운다 |
| `Runtime/UnityMainThreadDispatcher` | 백그라운드 콜백(HTTP 응답, 실시간 메시지)을 메인 스레드 `Update` 에서 실행 |
| `Runtime/PlayerPrefsTokenStore` | 토큰을 PlayerPrefs 에 저장 (앱 재시작 후 자동 로그인) — 아래 보안 한계 참고 |
| `Runtime/UnityWebRequestHandler` | WebGL 용 HTTP 처리기 (UnityWebRequest) |
| `Runtime/link.xml` | IL2CPP 코드 제거에서 SDK·SignalR 어셈블리 보존 |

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
    private NeoRealtimeConnection _hub;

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

        _hub = new NeoRealtimeConnection(_neo, "/hubs/heroes");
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

### IL2CPP (iOS · Android · 콘솔)

- 프레임워크 DTO(로그인·토큰·회원)는 `NeoClientJsonContext`(System.Text.Json 소스 생성)로 직렬화한다 — 리플렉션이 없다.
- 게임 DTO 는 자기 소스 생성 컨텍스트를 등록한다. 등록하지 않으면 리플렉션으로 직렬화하는데, IL2CPP 에서는 코드 제거로 속성이 사라질 수 있다.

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

| 항목 | 상태 |
|---|---|
| HTTP API · 회원 세션 | `UnityWebRequestHandler` 로 동작 (브라우저 fetch). 서버는 게임 도메인에 대한 **CORS** 를 허용해야 한다 |
| 실시간 (`Neo.Client.Realtime`) | **동작하지 않는다.** .NET SignalR 클라이언트는 소켓·스레드가 필요한데 WebGL 에는 없다. WebGL 빌드에서는 브라우저용 `@microsoft/signalr` 을 `.jslib` 로 감싸 쓰거나, 다음 단계의 TypeScript SDK 를 쓴다 |
| 스레드 | WebGL 은 단일 스레드다. `Task.Run`·`Thread` 를 쓰지 말고, `.Result`·`.Wait()` 로 막으면 멈춘다 — 항상 `await` |
| 토큰 저장 | PlayerPrefs 는 IndexedDB 에 저장된다 (브라우저 저장소 정리 시 사라짐) |
| 시간 초과 | `NeoClientOptions.Timeout` 은 Task 타이머로 재므로 동작하지만, 브라우저 요청 자체는 취소되지 않고 끝까지 간다 |

## 보안 한계 — PlayerPrefsTokenStore

PlayerPrefs 는 **암호화되지 않는다** (Windows 레지스트리, macOS plist, Android SharedPreferences, WebGL IndexedDB 에 평문).
리프레시 토큰은 서버 설정 `Neo:Jwt:RefreshTokenDays`(기본 30일) 동안 유효하므로, 루팅·탈옥 기기나 PC 에서는 읽어 갈 수 있다.

- 출시 빌드에서는 iOS Keychain · Android Keystore 를 쓰는 `ITokenStore` 를 직접 구현해 바꾸기를 권한다 (메서드 3개: Load · Save · Clear).
- 서버는 회전된 리프레시 토큰이 다시 쓰이면 그 로그인의 토큰을 모두 폐기한다 — 복사된 토큰은 원래 기기와 복사본 중 한쪽이 갱신하는 순간 둘 다 끊긴다.
- 로그아웃(`LogoutAsync`)은 서버에서 토큰을 폐기하고 저장소를 지운다.
