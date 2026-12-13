using Neo.Client.Realtime;
using Neo.Identity.Contracts;
using Neo.Identity.TestHost;

namespace Neo.Client.Tests;

/// <summary>NeoRealtimeConnection 을 실제 허브(TestHost /hubs/test)에 붙여 확인한다.</summary>
public class RealtimeTests : IClassFixture<ClientHostFactory>
{
    private const string Password = "Passw0rd!";
    private readonly ClientHostFactory _factory;

    public RealtimeTests(ClientHostFactory factory) => _factory = factory;

    internal static async Task<(NeoClient Client, string UserId)> SignedInClientAsync(ClientHostFactory factory, string? email = null, ITokenStore? store = null)
    {
        var (client, _) = factory.NewClient(store);
        email ??= $"rt-{Guid.NewGuid():N}@neo.test";
        var registered = await client.Auth.RegisterAsync(new RegisterRequest { Email = email, Password = Password });
        if (registered.IsFailure && registered.Error!.Code != "account.duplicate") Assert.Fail(registered.ToString());
        var login = await client.Auth.LoginAsync(email, Password);
        Assert.True(login.IsSuccess, login.ToString());
        return (client, client.Auth.User!.Id);
    }

    [Fact]
    public async Task Connects_with_jwt_receives_push_and_invokes()
    {
        var (client, userId) = await SignedInClientAsync(_factory);
        await using var hub = _factory.NewHub(client, TestHostRoutes.GameHub);
        var states = new List<RealtimeState>();
        hub.StateChanged += states.Add;
        var pushed = new TaskCompletionSource<TestPush>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var subscription = hub.On<TestPush>(TestHostRoutes.PushedMethod, p => pushed.TrySetResult(p));

        var started = await hub.StartAsync();
        Assert.True(started.IsSuccess, started.ToString());
        Assert.Equal(RealtimeState.Connected, hub.State);
        Assert.Contains(RealtimeState.Connected, states);

        Assert.Equal($"{userId}:hi", await hub.InvokeAsync<string>("Echo", "hi"));
        Assert.True(await hub.InvokeAsync<bool>("IsOnline", userId));

        // 서버 쪽 IRealtimeNotifier 로 이 사용자에게 push
        var push = await client.PostAsync(TestHostRoutes.Push, new TestPush("보상", 7));
        Assert.True(push.IsSuccess, push.ToString());
        var received = await Wait.ForAsync(pushed);
        Assert.Equal("보상", received.Text);
        Assert.Equal(7, received.Score);

        await hub.StopAsync();
        Assert.Equal(RealtimeState.Disconnected, hub.State);

        // 연결을 끊으면 프레즌스에서 빠진다
        var (other, _) = await SignedInClientAsync(_factory);
        await using var observer = _factory.NewHub(other, TestHostRoutes.GameHub);
        Assert.True((await observer.StartAsync()).IsSuccess);
        await Wait.UntilAsync(() => !observer.InvokeAsync<bool>("IsOnline", userId).GetAwaiter().GetResult(), because: "오프라인 반영");
    }

    [Fact]
    public async Task Not_signed_in_is_rejected_before_connecting()
    {
        var (client, _) = _factory.NewClient();
        await using var hub = _factory.NewHub(client, TestHostRoutes.GameHub);

        var started = await hub.StartAsync();

        Assert.Equal(ApiErrorCodes.NotSignedIn, started.Error!.Code);
        Assert.Equal(401, started.Error.Status);
        Assert.Equal(RealtimeState.Disconnected, hub.State);
    }

    [Fact]
    public async Task Invalid_token_is_rejected_by_the_server()
    {
        var store = new InspectableTokenStore
        {
            Tokens = new StoredTokens { AccessToken = "not-a-jwt", AccessExpiresAtUtc = DateTime.UtcNow.AddHours(1) },   // 리프레시 토큰 없음 → 갱신 불가
        };
        var (client, _) = _factory.NewClient(store);
        Assert.True(await client.Auth.RestoreAsync());
        await using var hub = _factory.NewHub(client, TestHostRoutes.GameHub);

        var started = await hub.StartAsync();

        Assert.True(started.IsFailure);
        Assert.Equal(401, started.Error!.Status);
        Assert.Equal(RealtimeState.Disconnected, hub.State);
    }
}

/// <summary>DuplicateConnections = KickPrevious: 같은 계정이 다른 기기에서 접속하면 이전 연결이 끊긴다.</summary>
public class RealtimeKickTests : IClassFixture<KickPreviousHostFactory>
{
    private readonly KickPreviousHostFactory _factory;

    public RealtimeKickTests(KickPreviousHostFactory factory) => _factory = factory;

    [Fact]
    public async Task Second_device_kicks_the_first()
    {
        var email = $"kick-{Guid.NewGuid():N}@neo.test";
        var (phone, userId) = await RealtimeTests.SignedInClientAsync(_factory, email);
        var (tablet, _) = await RealtimeTests.SignedInClientAsync(_factory, email);

        await using var first = _factory.NewHub(phone, TestHostRoutes.GameHub);
        var kicked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        first.Kicked += reason => kicked.TrySetResult(reason);
        Assert.True((await first.StartAsync()).IsSuccess);

        await using var second = _factory.NewHub(tablet, TestHostRoutes.GameHub);
        Assert.True((await second.StartAsync()).IsSuccess);

        var reason = await Wait.ForAsync(kicked);
        Assert.False(string.IsNullOrEmpty(reason));
        Assert.True(first.WasKicked);
        await Wait.UntilAsync(() => first.State == RealtimeState.Disconnected, because: "쫓겨난 연결은 재연결하지 않는다");

        // 두 번째 기기는 계속 연결되어 있고 온라인으로 보인다
        Assert.Equal(RealtimeState.Connected, second.State);
        Assert.True(await second.InvokeAsync<bool>("IsOnline", userId));
        Assert.Equal($"{userId}:still", await second.InvokeAsync<string>("Echo", "still"));
    }
}
