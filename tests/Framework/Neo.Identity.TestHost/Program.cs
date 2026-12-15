using Microsoft.EntityFrameworkCore;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Data.InMemory;
using Neo.Identity;
using Neo.Identity.Blazor;
using Neo.Identity.TestHost;
using Neo.Identity.TestHost.Components;
using Neo.Infrastructure;
using Neo.Infrastructure.Realtime;
using Neo.Realtime;
using Neo.Web;

// 프레임워크만으로 구성한 웹 앱: 회원(쿠키·JWT·2단계·소셜·리프레시 토큰) + 회원 화면 + SPA 폴백 + 다국어 + 실시간(SignalR).
var builder = WebApplication.CreateBuilder(args);

builder.AddNeoWeb();
builder.Services.AddRazorComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddNeoAccountPages();

builder.Services.AddNeoSqliteMemory<TestHostDbContext>(builder.Configuration["Neo:Database:DatabaseName"] ?? "neo-identity-tests");
builder.Services.AddNeoIdentity<NeoUser, TestHostDbContext>(builder.Configuration);
builder.Services.AddNeoInfrastructure();
builder.Services.AddNeoRealtime<TestGameHub>(builder.Configuration);   // 실시간 (Neo.Client.Realtime 테스트)

var app = builder.Build();

await app.Services.InitializeNeoDatabaseAsync<TestHostDbContext>(DatabaseInitializeMode.EnsureCreated);

app.UseNeoWeb();

app.MapNeoAccountEndpoints();
if (app.Services.GetRequiredService<NeoIdentityOptions>().Sanctions.Enabled)
    app.MapNeoSanctionEndpoints();   // 제재 테스트 (Neo:Identity:Sanctions:Enabled)
app.MapGet(TestHostRoutes.SecureApi, (System.Security.Claims.ClaimsPrincipal user) => Results.Ok(new { name = user.Identity!.Name }))
    .RequireAuthorization();
app.MapNeoHub<TestGameHub>(TestHostRoutes.GameHub);
app.MapNeoPresenceEndpoints();   // 접속자 목록 · 수
app.MapPost(TestHostRoutes.Push, async (TestPush push, System.Security.Claims.ClaimsPrincipal user, IRealtimeNotifier notifier) =>
{
    var userId = user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value;
    await notifier.SendToUserAsync(userId, TestHostRoutes.PushedMethod, push);
    return Results.NoContent();
}).RequireAuthorization();
// If-Match · ETag 확인용 (행 버전 3 고정): 맞으면 200 + ETag "4", 다르면 412, 형식이 틀리면 400
app.MapPut(TestHostRoutes.Versioned, (TestPush body, HttpContext http) =>
{
    if (!Neo.Web.Errors.NeoResults.TryParseIfMatch(http.Request.Headers.IfMatch, out var version)) return Neo.Web.Errors.NeoResults.InvalidIfMatch(http);
    if (version is not null && version != 3) return Neo.Web.Errors.NeoResults.Problem(Neo.Core.Results.Error.VersionMismatch(), http);
    Neo.Web.Errors.NeoResults.SetETag(http, 4);
    return Results.Ok(body with { Score = body.Score + 1 });
}).RequireAuthorization();
app.MapRazorComponents<App>().AddNeoAccountPages();
app.MapNeoSpa("app");

app.Run();

/// <summary>WebApplicationFactory 진입점.</summary>
public partial class Program;

namespace Neo.Identity.TestHost
{
    public sealed class TestHostDbContext(DbContextOptions<TestHostDbContext> options) : NeoIdentityDbContext<NeoUser>(options);

    public static class TestHostRoutes
    {
        /// <summary>로그인한 사용자만 부를 수 있는 API (쿠키·JWT 확인용).</summary>
        public const string SecureApi = "/api/test/secure";

        /// <summary>로그인한 사용자만 볼 수 있는 Blazor 화면.</summary>
        public const string SecurePage = "/secure";

        public const string SecurePageText = "neo-secure-page";

        /// <summary>실시간 허브 (NeoHub, 로그인 필요).</summary>
        public const string GameHub = "/hubs/test";

        /// <summary>로그인한 사용자에게 IRealtimeNotifier 로 push 한다.</summary>
        public const string Push = "/api/test/push";

        public const string PushedMethod = "test.pushed";

        /// <summary>If-Match 가 "3" 이어야 하는 PUT (412 · ETag 확인).</summary>
        public const string Versioned = "/api/test/versioned";
    }
}

namespace Neo.Identity.TestHost
{
    /// <summary>실시간 테스트 허브: 프레즌스·중복 접속은 NeoHub 가 처리한다.</summary>
    public sealed class TestGameHub : NeoHub
    {
        public string Echo(string message) => $"{UserId}:{message}";

        public Task<bool> IsOnline(string userId) => Presence.IsOnlineAsync(userId);

        /// <summary>프레즌스에 이 사용자의 연결이 이 연결 하나뿐인가 (중복 접속 정책 확인).</summary>
        public async Task<bool> IsOnlyConnection()
            => (await Presence.GetConnectionsAsync(UserId!)).SequenceEqual([Context.ConnectionId]);
    }

    public sealed record TestPush(string Text, int Score);
}
