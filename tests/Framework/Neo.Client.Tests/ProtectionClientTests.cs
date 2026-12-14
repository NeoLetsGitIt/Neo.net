using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Neo.Client.Realtime;
using Neo.Identity;
using Neo.Identity.Contracts;
using Neo.Identity.TestHost;

namespace Neo.Client.Tests;

/// <summary>제재: 적용하는 순간 실시간 연결이 끊기고(neo.kicked "sanctioned"), API · 재접속이 막힌다. 해제하면 그대로 이어 쓴다.</summary>
public class SanctionClientTests : IClassFixture<SanctionHostFactory>
{
    private readonly SanctionHostFactory _factory;

    public SanctionClientTests(SanctionHostFactory factory) => _factory = factory;

    private async Task<SanctionDto> ApplyAsync(string userId)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISanctionService>()
            .ApplyAsync(userId, new ApplySanctionRequest { Reason = "cheating", DurationMinutes = 10 }, actorId: null);
        Assert.True(result.IsSuccess, result.Error.Message);
        return result.Value;
    }

    private async Task LiftAsync(Guid id)
    {
        await using var scope = _factory.Services.CreateAsyncScope();
        var result = await scope.ServiceProvider.GetRequiredService<ISanctionService>().LiftAsync(id, new LiftSanctionRequest(), actorId: null);
        Assert.True(result.IsSuccess, result.Error.Message);
    }

    [Fact]
    public async Task Sanction_kicks_the_live_connection_and_blocks_until_lifted()
    {
        var (client, userId) = await RealtimeTests.SignedInClientAsync(_factory);
        var sanctionedEvents = new List<ApiError>();
        client.Sanctioned += sanctionedEvents.Add;

        await using var hub = _factory.NewHub(client, TestHostRoutes.GameHub);
        var kicked = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        hub.Kicked += reason => kicked.TrySetResult(reason);
        Assert.True((await hub.StartAsync()).IsSuccess);
        Assert.True(await hub.InvokeAsync<bool>("IsOnline", userId));   // 서버에 등록됐다

        var sanction = await ApplyAsync(userId);

        Assert.Equal("sanctioned", await Wait.ForAsync(kicked));
        Assert.True(hub.WasKicked);
        await Wait.UntilAsync(() => hub.State == RealtimeState.Disconnected, because: "제재로 끊긴 연결은 재연결하지 않는다");

        // API 도 재접속도 막힌다 — 오류에 사유 · 종료 시각이 온다
        var me = await client.Auth.MeAsync();
        Assert.True(me.Error!.IsSanctioned, me.ToString());
        Assert.Equal("cheating", me.Error.SanctionReason);
        Assert.Equal(sanction.EndsAtUtc, me.Error.SanctionEndsAtUtc);
        Assert.Contains(sanctionedEvents, e => e.SanctionReason == "cheating");
        Assert.False((await hub.StartAsync()).IsSuccess);

        // 세션은 지우지 않는다 — 해제하면 그대로 다시 쓴다
        Assert.True(client.Auth.IsSignedIn);
        await LiftAsync(sanction.Id);
        Assert.True((await client.Auth.MeAsync()).IsSuccess);
        Assert.True((await hub.StartAsync()).IsSuccess);
    }
}

/// <summary>NeoClient 가 429 · 426 · 멱등 오류를 형식 있는 오류로 돌려주고, 429 를 Retry-After 만큼 기다려 다시 보낸다.</summary>
public class ProtectionErrorTests
{
    /// <summary>미리 정한 응답을 차례로 돌려준다.</summary>
    private sealed class ScriptedHandler(params Func<HttpRequestMessage, HttpResponseMessage>[] replies) : HttpMessageHandler
    {
        public List<(HttpRequestMessage Request, string? Body)> Requests { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add((request, request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken)));
            return replies[Math.Min(Requests.Count - 1, replies.Length - 1)](request);
        }
    }

    private static HttpResponseMessage Problem(int status, string json, string? retryAfter = null)
    {
        var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent(json, Encoding.UTF8, "application/problem+json") };
        if (retryAfter is not null) response.Headers.TryAddWithoutValidation("Retry-After", retryAfter);
        return response;
    }

    private static HttpResponseMessage Ok() => new(HttpStatusCode.OK) { Content = new StringContent("{\"ok\":true}", Encoding.UTF8, "application/json") };

    private static NeoClient Client(ScriptedHandler handler, Action<NeoClientOptions>? configure = null)
    {
        var options = new NeoClientOptions { BaseUrl = new Uri("https://api.test/"), HttpMessageHandler = handler, ClientVersion = "1.0 (test)" };
        configure?.Invoke(options);
        return new NeoClient(options);
    }

    private sealed record Buy(string Item);

    private sealed record Done(bool Ok);

    [Fact]
    public async Task Economy_wallet_ledger_and_shortfall()
    {
        var handler = new ScriptedHandler(
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"ownerId":"u1","currencies":[{"kind":"currency","code":"gold","amount":70}],"items":[{"kind":"item","code":"sword","amount":1}]}""", Encoding.UTF8, "application/json") },
            _ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""{"entries":[{"id":9,"operationId":"6f1c1a52-6f5e-4b9f-9a54-0d6b1a8f2a10","kind":"currency","code":"gold","delta":-30,"balanceAfter":70,"reason":"shop.purchase","referenceId":"o1","createdAtUtc":"2026-12-01T00:00:00Z"}],"nextBefore":null}""", Encoding.UTF8, "application/json") },
            _ => Problem(409, """{"code":"economy.insufficient_balance","detail":"Not enough gold","assetKind":"currency","assetCode":"gold","required":100,"available":70}"""));
        using var client = Client(handler);

        var wallet = await client.Economy.GetWalletAsync();
        Assert.Equal(70, Assert.Single(wallet.Value!.Currencies).Amount);
        Assert.Equal("sword", Assert.Single(wallet.Value.Items).Code);
        Assert.Equal("/api/economy/me", handler.Requests[0].Request.RequestUri!.AbsolutePath);

        var ledger = await client.Economy.GetLedgerAsync(before: 42, take: 10);
        Assert.Equal("?before=42&take=10", handler.Requests[1].Request.RequestUri!.Query);
        Assert.Equal(-30, Assert.Single(ledger.Value!.Entries).Delta);
        Assert.Null(ledger.Value.NextBefore);

        var buy = (await client.PostAsync<Buy, Done>("api/shop/buy", new Buy("sword"))).Error!;
        Assert.True(buy.IsInsufficientBalance);
        Assert.Equal("gold", buy.Shortfall!.Code);
        Assert.Equal(100, buy.Shortfall.Required);
        Assert.Equal(70, buy.Shortfall.Available);
    }

    [Fact]
    public async Task Typed_errors_for_429_426_and_idempotency()
    {
        var handler = new ScriptedHandler(
            _ => Problem(429, """{"code":"rate_limited","detail":"slow","retryAfterSeconds":5}""", "5"),
            _ => Problem(426, """{"code":"client.update_required","detail":"update","minimumVersion":"2.0","updateUrl":"https://store.test/app"}"""),
            _ => Problem(409, """{"code":"idempotency.in_progress","detail":"busy"}""", "1"),
            _ => Problem(422, """{"code":"idempotency.key_reused","detail":"reused"}"""));
        using var client = Client(handler);
        var updates = new List<ApiError>();
        client.UpdateRequired += updates.Add;
        var options = new RequestOptions { Anonymous = true, IdempotencyKey = RequestOptions.NewIdempotencyKey() };

        var limited = (await client.PostAsync<Buy, Done>("api/buy", new Buy("a"), options)).Error!;
        Assert.True(limited.IsRateLimited);
        Assert.Equal(ApiErrorCodes.RateLimited, limited.Code);
        Assert.Equal(TimeSpan.FromSeconds(5), limited.RetryAfter);

        var old = (await client.PostAsync<Buy, Done>("api/buy", new Buy("a"), options)).Error!;
        Assert.True(old.IsUpdateRequired);
        Assert.Equal("2.0", old.MinimumVersion);
        Assert.Equal("https://store.test/app", old.UpdateUrl);
        Assert.Same(old, Assert.Single(updates));

        var busy = (await client.PostAsync<Buy, Done>("api/buy", new Buy("a"), options)).Error!;
        Assert.True(busy.IsIdempotencyInProgress);
        Assert.Equal(TimeSpan.FromSeconds(1), busy.RetryAfter);

        Assert.True((await client.PostAsync<Buy, Done>("api/buy", new Buy("a"), options)).Error!.IsIdempotencyKeyReused);
    }

    [Fact]
    public async Task Retries_429_only_when_enabled_and_within_the_limit()
    {
        Func<HttpRequestMessage, HttpResponseMessage> limited = _ => Problem(429, """{"code":"rate_limited"}""", "1");
        var options = new RequestOptions { Anonymous = true, IdempotencyKey = "k-1" };

        var off = new ScriptedHandler(limited, _ => Ok());
        using (var client = Client(off))
            Assert.True((await client.PostAsync<Buy, Done>("api/buy", new Buy("a"), options)).Error!.IsRateLimited);
        Assert.Single(off.Requests);

        var on = new ScriptedHandler(limited, _ => Ok());
        using (var client = Client(on, o => o.RateLimitRetries = 2))
        {
            var result = await client.PostAsync<Buy, Done>("api/buy", new Buy("a"), options);
            Assert.True(result.IsSuccess, result.ToString());
            Assert.True(result.Value.Ok);
        }

        Assert.Equal(2, on.Requests.Count);
        Assert.Equal(on.Requests[0].Body, on.Requests[1].Body);
        Assert.Equal("k-1", on.Requests[1].Request.Headers.GetValues(NeoClient.IdempotencyKeyHeader).Single());

        var tooLong = new ScriptedHandler(_ => Problem(429, """{"code":"rate_limited"}""", "60"), _ => Ok());
        using (var client = Client(tooLong, o => o.RateLimitRetries = 3))
            Assert.True((await client.PostAsync<Buy, Done>("api/buy", new Buy("a"), options)).Error!.IsRateLimited);
        Assert.Single(tooLong.Requests);
    }
}
