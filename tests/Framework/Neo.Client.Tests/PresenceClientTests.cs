using System.Collections.Concurrent;
using Neo.Client.Realtime;
using Neo.Identity.TestHost;

namespace Neo.Client.Tests;

/// <summary>접속자 목록 · 수 (neo.Presence → MapNeoPresenceEndpoints) 와 접속 · 퇴장 알림 (neo.presence → PresenceChanged).</summary>
public class PresenceClientTests : IClassFixture<PresenceEventsHostFactory>
{
    private readonly PresenceEventsHostFactory _factory;

    public PresenceClientTests(PresenceEventsHostFactory factory) => _factory = factory;

    [Fact]
    public async Task Lists_and_counts_online_users_and_announces_join_and_leave()
    {
        var (watcher, watcherId) = await RealtimeTests.SignedInClientAsync(_factory);
        await using var watcherHub = _factory.NewHub(watcher, TestHostRoutes.GameHub);
        var changes = new ConcurrentQueue<PresenceChangedMessage>();
        watcherHub.PresenceChanged += changes.Enqueue;
        Assert.True((await watcherHub.StartAsync()).IsSuccess);

        var (player, playerId) = await RealtimeTests.SignedInClientAsync(_factory);
        await using var playerHub = _factory.NewHub(player, TestHostRoutes.GameHub);
        Assert.True((await playerHub.StartAsync()).IsSuccess);
        // 같은 사람이 두 번째 기기로 붙어도 접속 알림 · 접속자 수는 한 번
        await using var secondDevice = _factory.NewHub(player, TestHostRoutes.GameHub);
        Assert.True((await secondDevice.StartAsync()).IsSuccess);

        await Wait.UntilAsync(() => changes.Any(c => c.UserId == playerId && c.Online), because: "접속 알림");

        // 목록: 사용자 ID 순서, take 로 쪽을 나눠 끝까지 읽으면 둘 다 있다
        var all = new List<string>();
        string? after = null;
        do
        {
            var page = await watcher.Presence.GetOnlineUsersAsync(after, take: 1);
            Assert.True(page.IsSuccess, page.ToString());
            Assert.True(page.Value.UserIds.Count <= 1);
            all.AddRange(page.Value.UserIds);
            after = page.Value.Next;
        }
        while (after is not null);
        Assert.Equal(all.Order(StringComparer.Ordinal), all);
        Assert.Contains(watcherId, all);
        Assert.Single(all, id => id == playerId);

        var count = await watcher.Presence.GetOnlineCountAsync();
        Assert.True(count.IsSuccess, count.ToString());
        Assert.Equal(all.Count, count.Value.Count);

        // 한 기기만 나가면 아직 접속 중, 마지막 기기까지 나가면 퇴장 알림
        await secondDevice.StopAsync();
        await playerHub.StopAsync();
        await Wait.UntilAsync(() => changes.Any(c => c.UserId == playerId && !c.Online), because: "퇴장 알림");
        Assert.Single(changes, c => c.UserId == playerId && c.Online);
        Assert.Single(changes, c => c.UserId == playerId && !c.Online);
        var left = await watcher.Presence.GetOnlineUsersAsync(take: 500);
        Assert.DoesNotContain(playerId, left.Value.UserIds);
        Assert.Contains(watcherId, left.Value.UserIds);
    }

    [Fact]
    public async Task Requires_sign_in()
    {
        var (anonymous, _) = _factory.NewClient();
        var page = await anonymous.Presence.GetOnlineUsersAsync();
        Assert.Equal(401, page.Status);
    }
}

/// <summary>기본 설정(PresenceEvents 끔)에서는 neo.presence 를 보내지 않는다.</summary>
public class PresenceEventsOffTests : IClassFixture<ClientHostFactory>
{
    private readonly ClientHostFactory _factory;

    public PresenceEventsOffTests(ClientHostFactory factory) => _factory = factory;

    [Fact]
    public async Task No_presence_events_by_default()
    {
        var (watcher, _) = await RealtimeTests.SignedInClientAsync(_factory);
        await using var watcherHub = _factory.NewHub(watcher, TestHostRoutes.GameHub);
        var changes = 0;
        watcherHub.PresenceChanged += _ => Interlocked.Increment(ref changes);
        Assert.True((await watcherHub.StartAsync()).IsSuccess);

        var (player, playerId) = await RealtimeTests.SignedInClientAsync(_factory);
        await using var playerHub = _factory.NewHub(player, TestHostRoutes.GameHub);
        Assert.True((await playerHub.StartAsync()).IsSuccess);
        Assert.True(await playerHub.InvokeAsync<bool>("IsOnline", playerId));   // 첫 호출의 답은 서버가 접속을 기록한 뒤에 온다
        Assert.True(await watcherHub.InvokeAsync<bool>("IsOnline", playerId));
        await Task.Delay(300);
        Assert.Equal(0, changes);
    }
}
