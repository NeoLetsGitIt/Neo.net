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
app.MapGet(TestHostRoutes.SecureApi, (System.Security.Claims.ClaimsPrincipal user) => Results.Ok(new { name = user.Identity!.Name }))
    .RequireAuthorization();
app.MapNeoHub<TestGameHub>(TestHostRoutes.GameHub);
app.MapPost(TestHostRoutes.Push, async (TestPush push, System.Security.Claims.ClaimsPrincipal user, IRealtimeNotifier notifier) =>
{
    var userId = user.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)!.Value;
    await notifier.SendToUserAsync(userId, TestHostRoutes.PushedMethod, push);
    return Results.NoContent();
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
    }
}

namespace Neo.Identity.TestHost
{
    /// <summary>실시간 테스트 허브: 프레즌스·중복 접속은 NeoHub 가 처리한다.</summary>
    public sealed class TestGameHub : NeoHub
    {
        public string Echo(string message) => $"{UserId}:{message}";

        public Task<bool> IsOnline(string userId) => Presence.IsOnlineAsync(userId);
    }

    public sealed record TestPush(string Text, int Score);
}
