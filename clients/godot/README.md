# Neo.net Client for Godot 4 (.NET)

> **엔진 검증: Godot 4.7.2 .NET (Windows, 헤드리스)** — `addons/neo_client` 와 NuGet `Neo.Client` · `Neo.Client.Realtime` 으로 만든 프로젝트를 실제 서버에 붙여
> 가입 · 로그인 · 만료 뒤 자동 갱신 · `user://` 토큰 저장과 복원 · 게스트(같은 기기 → 같은 계정) · 허브 연결과 푸시 · `neo.kicked` · 메인 스레드 전달 · 로그아웃까지 19개 항목을 확인했다.
> 모바일 · 웹 내보내기는 아직 확인하지 않았다. SDK 본체는 저장소의 통합 테스트(`tests/Framework/Neo.Client.Tests`)로도 실제 서버에 붙여 검증한다.

Godot 4 의 C# 프로젝트(.NET 8, `Godot.NET.Sdk`)는 보통의 csproj 라서 NuGet 패키지를 그대로 받는다. Unity 처럼 DLL 을 모을 필요가 없다.
net8.0 프로젝트는 SDK 의 netstandard2.1 판을 받는다 (net10.0 판은 .NET 10 앱용).

| 구성                                             | 내용                                                                                       |
| ------------------------------------------------ | ------------------------------------------------------------------------------------------ |
| NuGet `Neo.Client` · `Neo.Client.Realtime`       | HTTP API · 회원 세션 · 실시간 연결                                                         |
| `addons/neo_client/NeoGodot.cs`                  | `NeoGodot.MainThread` — 백그라운드 콜백을 메인 스레드에서 실행 (노드 · Autoload 필요 없음) |
| `addons/neo_client/GodotMainThreadDispatcher.cs` | 예전 방식 (Autoload 노드, `[Obsolete]`) — 그대로 동작한다                                  |
| `addons/neo_client/FileTokenStore.cs`            | 토큰을 `user://neo_tokens.json` 에 저장 — 아래 보안 한계 참고                              |
| `addons/neo_client/FileDeviceCredentialStore.cs` | 게스트 로그인의 기기 ID · 비밀값을 `user://neo_device.json` 에 저장 (로그아웃해도 남는다)  |

## 설치

```powershell
dotnet add package Neo.Client
dotnet add package Neo.Client.Realtime
```

(로컬 패키지: `./scripts/pack-framework.ps1 -Version 0.1.0-local` 결과 `artifacts/nuget` 을 NuGet 소스로 추가.)

`addons/neo_client` 폴더를 게임 프로젝트의 `addons/` 로 복사한다. 노드가 아닌 클래스뿐이라 Autoload 등록은 필요 없고,
복사 대신 csproj 에서 링크로 가져와도 된다 (여러 프로젝트가 한 벌을 함께 쓸 때 — 저장소의 샘플이 이렇게 한다):

```xml
<ItemGroup>
  <Compile Include="..\neo-sdk\addons\neo_client\*.cs" Exclude="..\neo-sdk\addons\neo_client\GodotMainThreadDispatcher.cs" LinkBase="neo_client" />
</ItemGroup>
```

`NeoGodot.MainThread` 는 처음 읽을 때(메인 스레드 — 첫 씬의 `_Ready`) `SceneTree.ProcessFrame` 에 걸려 매 프레임 쌓인 콜백을 실행한다 (일시정지 중에도).
콜백 예외는 `GD.PushError` 로 남기고 다음 콜백을 이어 실행한다. SceneTree 가 아닌 직접 만든 메인 루프면 `new QueueDispatcher()` 를 만들어 루프에서 `Drain()` 을 부른다.

## 사용

```csharp
using Godot;
using Neo.Client;
using Neo.Client.Godot;
using Neo.Client.Realtime;

public partial class Main : Node
{
    private NeoClient _neo = null!;
    private NeoRealtimeConnection _hub = null!;

    public override async void _Ready()
    {
        _neo = new NeoClient(new NeoClientOptions
        {
            BaseUrl = new Uri("https://api.example.com/"),
            Language = TranslationServer.GetLocale().StartsWith("ko") ? "ko" : "en",
            ClientVersion = (string)ProjectSettings.GetSetting("application/config/version"),
            DeviceName = OS.GetModelName(),
            Dispatcher = NeoGodot.MainThread,   // 이벤트·구독 콜백이 메인 스레드에서 온다 (노드 · Autoload 필요 없음)
            TokenStore = new FileTokenStore(),
        });
        _neo.Auth.SessionEnded += _ => GetTree().ChangeSceneToFile("res://login.tscn");

        if (!await _neo.Auth.RestoreAsync())
        {
            var login = await _neo.Auth.LoginAsync(email, password);
            if (login.IsFailure) { GetNode<Label>("Error").Text = login.Error!.Message; return; }
        }

        _hub = new NeoRealtimeConnection(_neo, "/hubs/heroes");
        _hub.On<HeroRegistered>("heroes.registered", m => GetNode<Label>("Last").Text = m.Name);   // 메인 스레드라 노드를 바로 만진다
        _hub.Kicked += _ => GetNode<Label>("Error").Text = "다른 기기에서 로그인했습니다.";
        await _hub.StartAsync();
    }

    public override async void _ExitTree()
    {
        await _hub.DisposeAsync();
        _neo.Dispose();
    }
}
```

`await` 뒤 이어지는 코드는 Godot 의 SynchronizationContext 로 메인 스레드에서 돈다. 디스패처는 SDK 가 백그라운드에서 일으키는
이벤트(`SessionEnded`, `SignedIn`, 실시간 `On<T>` · `Kicked` · `StateChanged`)를 메인 스레드로 옮긴다.

## 게스트 로그인 · Apple/Google 로그인

```csharp
TokenStore = new FileTokenStore(),
DeviceCredentialStore = new FileDeviceCredentialStore(),

if (!await _neo.Auth.RestoreAsync()) await _neo.Auth.LoginAsGuestAsync();   // 가입 화면 없이 게스트로 시작
await _neo.Auth.UpgradeGuestAsync(email, password);                          // 같은 사용자 ID 로 정식 계정 전환

// 모바일: 네이티브 플러그인이 준 ID 토큰을 넘긴다 (Godot 에는 Apple · Google 로그인이 내장되어 있지 않다)
await _neo.Auth.LoginWithIdTokenAsync(ExternalTokenProviders.Google, idToken, nonce);
await _neo.Auth.LinkIdTokenAsync(ExternalTokenProviders.Apple, idToken, rawNonce);   // 게스트면 승격
```

nonce · 클라이언트 ID · 응답 코드는 Unity 문서(`clients/unity/com.neoletsgitit.client/README.md`)의 같은 절과 같다.

## 플랫폼 제약

| 대상                    | 상태                                                                                                                                                                                                                                           |
| ----------------------- | ---------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------------- |
| Windows · macOS · Linux | Windows 에서 확인 (Godot 4.7.2 .NET, 헤드리스). macOS · Linux 는 같은 .NET 8 런타임이라 동작해야 한다 — 미검증                                                                                                                                 |
| Android · iOS           | Godot 4 의 C# 모바일 내보내기는 Godot 버전에 따라 실험 단계다. iOS 는 NativeAOT 이므로 게임 DTO 는 System.Text.Json 소스 생성 컨텍스트를 `NeoClientOptions.JsonTypeInfoResolvers` 에 등록하고 `AllowReflectionSerialization = false` 를 권한다 |
| Web                     | Godot 4 의 C# 프로젝트는 (이 문서 작성 시점에) 웹 내보내기를 지원하지 않는다. 웹은 다음 단계의 TypeScript SDK 를 쓴다                                                                                                                          |

## 보안 한계 — FileTokenStore

파일은 **암호화되지 않는다** (Windows `%APPDATA%\Godot\app_userdata\<프로젝트>\`, Android 앱 전용 저장소 등).
리프레시 토큰은 서버 설정 `Neo:Jwt:RefreshTokenDays`(기본 30일) 동안 유효하므로 PC·루팅 기기에서는 읽어 갈 수 있다.
출시 빌드에서는 OS 보안 저장소(Keychain · Keystore · DPAPI)를 쓰는 `ITokenStore` 를 직접 구현해 바꾸기를 권한다.
서버는 회전된 토큰의 재사용을 감지하면 그 로그인의 토큰을 모두 폐기한다.
`FileDeviceCredentialStore` 의 기기 비밀값도 평문이다 — 읽히면 그 게스트 계정에 들어올 수 있다.
