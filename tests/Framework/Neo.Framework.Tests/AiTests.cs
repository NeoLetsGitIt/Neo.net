using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Neo.Ai;
using Neo.Ai.Contracts;
using Neo.Blazor.Components;
using Neo.Core.Results;
using Neo.Data.EntityFramework;

namespace Neo.Framework.Tests;

public sealed class AiTestDbContext(DbContextOptions<AiTestDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder) => modelBuilder.AddNeoAi();
}

/// <summary>AI 호출의 모델 선택 · 한도 · 사용 기록 (모델은 가짜).</summary>
public sealed class AiTests
{
    private sealed class FakeModel : IAiModelClient
    {
        public List<string> Models { get; } = [];

        public Func<CancellationToken, Task<AiModelAnswer>> Answer { get; set; } = _ => Task.FromResult(new AiModelAnswer("답", 1_000, 200));

        public Task<AiModelAnswer> AskAsync(AiOptions options, AiModelOptions model, AiRequest request, CancellationToken cancellationToken)
        {
            lock (Models) Models.Add(model.Id);
            return Answer(cancellationToken);
        }
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Fixture : IAsyncDisposable
    {
        private readonly string _path = Path.Combine(Path.GetTempPath(), $"neo-ai-{Guid.NewGuid():N}.db");

        public FakeModel Model { get; } = new();

        public Clock Clock { get; } = new(new DateTimeOffset(2026, 12, 26, 3, 0, 0, TimeSpan.Zero));

        public IConfigurationRoot Configuration { get; private set; } = null!;

        public ServiceProvider Services { get; private set; } = null!;

        public IAiService Ai => Services.GetRequiredService<IAiService>();

        public static async Task<Fixture> CreateAsync(params (string Key, string? Value)[] settings)
        {
            var f = new Fixture();
            f.Configuration = new ConfigurationBuilder()
                .AddInMemoryCollection(settings.Prepend(("ApiKey", "test-key")).ToDictionary(s => "Neo:Ai:" + s.Item1, s => s.Item2)).Build();
            var services = new ServiceCollection();
            services.AddLogging();
            services.AddNeoDbContext<AiTestDbContext>((_, o) => o.UseSqlite(EconomyFixture.Connection(f._path)));
            services.AddSingleton<TimeProvider>(f.Clock);
            services.AddSingleton<IAiModelClient>(f.Model);
            services.AddNeoAi<AiTestDbContext>(f.Configuration);
            f.Services = services.BuildServiceProvider();
            await using var scope = f.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<AiTestDbContext>().Database.EnsureCreatedAsync();
            return f;
        }

        public async Task<List<NeoAiUsage>> UsagesAsync()
        {
            await using var scope = Services.CreateAsyncScope();
            return await scope.ServiceProvider.GetRequiredService<AiTestDbContext>().Set<NeoAiUsage>().OrderBy(u => u.AtUtc).ToListAsync();
        }

        public async ValueTask DisposeAsync()
        {
            await Services.DisposeAsync();
            File.Delete(_path);
        }
    }

    private static AiRequest Request(string? model = null) => new("test.summary", "요약해라") { Model = model };

    [Fact]
    public async Task Cheap_model_is_the_default_and_a_picked_model_is_used_once()
    {
        await using var f = await Fixture.CreateAsync();

        var first = await f.Ai.AskAsync("u1", Request());
        var picked = await f.Ai.AskAsync("u1", Request("Sonnet"));
        var after = await f.Ai.AskAsync("u1", Request(" "));

        Assert.Equal(["claude-haiku-5-5", "claude-sonnet-5-6", "claude-haiku-5-5"], f.Model.Models);
        Assert.Equal(("haiku", 0.0002m), (first.Value.Model, first.Value.CostUsd));   // 1,000 × 0.1 + 200 × 0.5
        Assert.Equal(("sonnet", 0.004m), (picked.Value.Model, picked.Value.CostUsd));
        Assert.Equal("haiku", after.Value.Model);
        Assert.Equal(4_400, (await f.UsagesAsync()).Sum(u => u.CostMicros));
        Assert.Equal(AiErrorCodes.UnknownModel, (await f.Ai.AskAsync("u1", Request("opus"))).Error.Code);
        Assert.Equal(3, f.Model.Models.Count);
    }

    [Fact]
    public void Only_jpeg_photos_within_the_size_are_read()
    {
        byte[] jpeg = [0xFF, 0xD8, 0xFF, 0xE0, 1];
        Assert.Equal(jpeg, AiImage.FromJpegBase64(Convert.ToBase64String(jpeg))!.Data.ToArray());
        Assert.Null(AiImage.FromJpegBase64(Convert.ToBase64String(jpeg), maxChars: 4));
        Assert.Null(AiImage.FromJpegBase64(Convert.ToBase64String([0x89, 0x50, 0x4E, 0x47, 1])));   // PNG
        Assert.Null(AiImage.FromJpegBase64("%%%%"));
        Assert.Null(AiImage.FromJpegBase64(null));
    }

    [Fact]
    public async Task Settings_change_the_default_the_prices_and_the_choices_while_running()
    {
        await using var f = await Fixture.CreateAsync(("Models:sonnet:InputPrice", "3"), ("Models:opus:Id", "claude-opus-5-6"), ("Models:opus:InputPrice", "4"), ("Models:opus:OutputPrice", "20"), ("Models:opus:ImageMaxEdge", "1568"), ("Models:opus:ImageMaxTokens", "1568"), ("Models:broken:Id", "x"));

        var s = f.Ai.Settings;
        Assert.Equal("haiku", s.Model);
        Assert.True(s.OnDevice);
        Assert.Equal([new("haiku", "Haiku"), new("sonnet", "Sonnet"), new AiModelDto("opus", "opus", 1568, 1568)], s.Models);   // 가격이 없는 모델은 빠진다
        Assert.Equal(0.005m, (await f.Ai.AskAsync("u1", Request("sonnet"))).Value.CostUsd);

        f.Configuration["Neo:Ai:Model"] = "sonnet";
        f.Configuration["Neo:Ai:OnDevice"] = "false";
        f.Configuration.Reload();
        Assert.Equal(("sonnet", false), (f.Ai.Settings.Model, f.Ai.Settings.OnDevice));
        Assert.Equal("sonnet", (await f.Ai.AskAsync("u1", Request())).Value.Model);

        f.Configuration["Neo:Ai:Model"] = "nope";
        f.Configuration.Reload();
        Assert.Empty(f.Ai.Settings.Models);
        Assert.Equal(AiErrorCodes.Off, (await f.Ai.AskAsync("u1", Request())).Error.Code);

        f.Configuration["Neo:Ai:Model"] = "haiku";
        f.Configuration["Neo:Ai:ApiKey"] = "";
        f.Configuration.Reload();
        Assert.Equal(string.Empty, f.Ai.Settings.Model);
        Assert.Equal(AiErrorCodes.Off, (await f.Ai.AskAsync("u1", Request())).Error.Code);
        Assert.Equal(2, f.Model.Models.Count);
    }

    [Fact]
    public async Task Daily_limit_counts_per_owner_and_resets_at_local_midnight()
    {
        await using var f = await Fixture.CreateAsync(("DailyLimit", "2"));
        Assert.True((await f.Ai.AskAsync("family-1", Request())).IsSuccess);
        Assert.True((await f.Ai.AskAsync("family-1", Request())).IsSuccess);

        var third = await f.Ai.AskAsync("family-1", Request());
        Assert.Equal((AiErrorCodes.DailyLimit, ErrorType.Conflict), (third.Error.Code, third.Error.Type));
        Assert.Contains("2", third.Error.Message);
        Assert.True((await f.Ai.AskAsync("family-2", Request())).IsSuccess);

        f.Clock.Now = new DateTimeOffset(2026, 12, 26, 15, 0, 0, TimeSpan.Zero);   // 한국 12월 27일 0시
        Assert.True((await f.Ai.AskAsync("family-1", Request())).IsSuccess);
        Assert.Equal(4, f.Model.Models.Count);
    }

    [Fact]
    public async Task Monthly_limit_holds_for_simultaneous_calls_and_resets_next_month()
    {
        // Sonnet 한 번의 최대 요금은 약 0.082 달러 — 0.2 달러면 동시에 두 번까지
        await using var f = await Fixture.CreateAsync(("MonthlyLimit", "0.2"), ("DailyLimit", "100"));
        var gate = new TaskCompletionSource();
        f.Model.Answer = async _ =>
        {
            await gate.Task;
            return new AiModelAnswer("답", 1_000, 7_000);
        };
        var calls = Enumerable.Range(0, 8).Select(i => Task.Run(() => f.Ai.AskAsync($"u{i}", Request("sonnet")))).ToList();
        while (calls.Count(c => c.IsCompleted) + f.Model.Models.Count < 8) await Task.Delay(10);
        gate.SetResult();
        var results = await Task.WhenAll(calls);

        Assert.InRange(results.Count(r => r.IsSuccess), 0, 2);
        Assert.All(results.Where(r => r.IsFailure), r => Assert.Equal(AiErrorCodes.MonthlyLimit, r.Error.Code));
        Assert.True((await f.UsagesAsync()).Sum(u => u.CostMicros) <= 200_000);

        for (var i = 0; i < 3; i++) await f.Ai.AskAsync("u9", Request("sonnet"));
        Assert.Equal(AiErrorCodes.MonthlyLimit, (await f.Ai.AskAsync("u9", Request("sonnet"))).Error.Code);
        f.Clock.Now = new DateTimeOffset(2026, 12, 31, 15, 0, 0, TimeSpan.Zero);   // 한국 1월 1일 0시
        Assert.True((await f.Ai.AskAsync("u9", Request("sonnet"))).IsSuccess);
    }

    [Fact]
    public async Task Failures_keep_the_cost_only_when_it_may_have_been_charged()
    {
        await using var f = await Fixture.CreateAsync(("MaxPromptChars", "100"));

        f.Model.Answer = _ => throw new AiRejectedException("400");
        Assert.Equal(AiErrorCodes.Failed, (await f.Ai.AskAsync("u1", Request())).Error.Code);
        Assert.Empty(await f.UsagesAsync());

        f.Model.Answer = _ => throw new HttpRequestException("끊김");
        Assert.Equal(AiErrorCodes.Failed, (await f.Ai.AskAsync("u1", Request())).Error.Code);
        Assert.True((await f.UsagesAsync()).Single().CostMicros > 8_000);   // 최대 요금 그대로

        f.Model.Answer = _ => Task.FromResult(new AiModelAnswer(null, 10, 10));   // 끝까지 답하지 못함
        Assert.Equal(AiErrorCodes.Failed, (await f.Ai.AskAsync("u1", Request())).Error.Code);
        Assert.Equal(2, (await f.UsagesAsync()).Count);

        Assert.Equal(AiErrorCodes.TooLarge, (await f.Ai.AskAsync("u1", new AiRequest("test", new string('가', 101)))).Error.Code);

        using var cancelled = new CancellationTokenSource();
        f.Model.Answer = async ct =>
        {
            await cancelled.CancelAsync();
            ct.ThrowIfCancellationRequested();
            return new AiModelAnswer("답", 1, 1);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => f.Ai.AskAsync("u1", Request(), cancelled.Token));
        Assert.Equal(3, (await f.UsagesAsync()).Count);
    }

    /// <summary>진짜 SDK 가 보내는 요청 모양과 답 읽기 (Claude API 대신 이 테스트의 서버가 받는다).</summary>
    [Fact]
    public async Task Claude_client_sends_model_image_and_schema()
    {
        JsonElement sent = default;
        string? key = null;
        var reply = (Status: 200, StopReason: "end_turn");
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var server = builder.Build();
        server.MapPost("/v1/messages", async (HttpContext http) =>
        {
            key = http.Request.Headers.Authorization;
            sent = await http.Request.ReadFromJsonAsync<JsonElement>();
            return reply.Status != 200
                ? Results.Json(new { type = "error", error = new { type = "invalid_request_error", message = "x" } }, statusCode: reply.Status)
                : Results.Json(new
                {
                    id = "msg_1",
                    type = "message",
                    role = "assistant",
                    model = "claude-haiku-5-5",
                    content = new[] { new { type = "text", text = "{\"a\":1}" } },
                    stop_reason = reply.StopReason,
                    stop_sequence = (string?)null,
                    usage = new { input_tokens = 12, output_tokens = 3 },
                });
        });
        await server.StartAsync();
        var options = new AiOptions { ApiKey = "test-key", BaseUrl = server.Urls.Single() };
        var request = new AiRequest("test", "읽어라") { System = "규칙", JsonSchema = """{"type":"object"}""", Image = new AiImage(new byte[] { 0xFF, 0xD8 }) };
        var client = new ClaudeModelClient();

        var answer = await client.AskAsync(options, options.Models["haiku"], request, default);

        Assert.Equal(new AiModelAnswer("{\"a\":1}", 12, 3), answer);
        Assert.Equal("Bearer test-key", key);
        Assert.Equal("claude-haiku-5-5", sent.GetProperty("model").GetString());
        Assert.Equal(16_000, sent.GetProperty("max_tokens").GetInt32());
        Assert.Equal("규칙", sent.GetProperty("system").GetString());
        var output = sent.GetProperty("output_config");
        Assert.Equal("medium", output.GetProperty("effort").GetString());
        Assert.Equal("object", output.GetProperty("format").GetProperty("schema").GetProperty("type").GetString());
        var content = sent.GetProperty("messages")[0].GetProperty("content");
        Assert.Equal("/9g=", content[0].GetProperty("source").GetProperty("data").GetString());
        Assert.Equal("image/jpeg", content[0].GetProperty("source").GetProperty("media_type").GetString());
        Assert.Equal("읽어라", content[1].GetProperty("text").GetString());

        reply = (200, "max_tokens");
        Assert.Null((await client.AskAsync(options, options.Models["haiku"], new AiRequest("test", "x"), default)).Text);
        reply = (400, "");
        await Assert.ThrowsAsync<AiRejectedException>(() => client.AskAsync(options, options.Models["haiku"], new AiRequest("test", "x"), default));
    }

    [Fact]
    public async Task Settings_endpoint_requires_login_and_never_shows_the_key()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Neo:Ai:ApiKey", "secret-key")]).Build();
        var host = await ProtectedHost.StartAsync(services: s => s.AddNeoAi<AiTestDbContext>(configuration), map: app => app.MapNeoAiEndpoints());
        await using var _ = host;

        using var anonymous = await host.Client.GetAsync(AiRoutes.Settings);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

        using var response = await host.Client.SendAsync(ProtectedHost.Request(HttpMethod.Get, AiRoutes.Settings, "u1"));
        var json = await response.Content.ReadAsStringAsync();
        Assert.Equal("""{"model":"haiku","onDevice":true,"models":[{"name":"haiku","title":"Haiku","imageMaxEdge":2576,"imageMaxTokens":4784},{"name":"sonnet","title":"Sonnet","imageMaxEdge":2576,"imageMaxTokens":4784}]}""", json);
    }

    [Fact]
    public async Task Blazor_select_lists_the_default_first_and_take_resets()
    {
        await using var services = new ServiceCollection().AddLogging().BuildServiceProvider();
        await using var renderer = new HtmlRenderer(services, services.GetRequiredService<ILoggerFactory>());
        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var settings = new AiSettingsDto("haiku", true, [new("haiku", "Haiku"), new("sonnet", "Sonnet")]);
            var output = await renderer.RenderComponentAsync<AiModelSelect>(ParameterView.FromDictionary(new Dictionary<string, object?> { ["Settings"] = settings }));
            return WebUtility.HtmlDecode(output.ToHtmlString());
        });
        Assert.Contains("Haiku (기본)", html);
        Assert.Contains("value=\"sonnet\"", html);
        Assert.Contains("Sonnet (이번 한 번만)", html);
    }
}
