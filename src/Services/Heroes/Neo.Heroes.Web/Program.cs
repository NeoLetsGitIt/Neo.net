using Neo.Economy;
using Neo.Heroes.Application;
using Neo.Heroes.Infrastructure;
using Neo.Heroes.Web.Api;
using Neo.Heroes.Web.Components;
using Neo.Heroes.Web.Realtime;
using Neo.Heroes.Contracts;
using Neo.Data;
using Neo.Identity;
using Neo.Identity.Blazor;
using Neo.Observability;
using Neo.Realtime;
using Neo.Web;

var builder = WebApplication.CreateBuilder(args);

// 1) 공통: 로그/추적/메트릭 → 웹 기본 구성
builder.AddNeoObservability();
builder.AddNeoWeb(o => o.ErrorPagePath = "/Error");

// 2) Blazor (페이지별로 대화형 렌더링 선택, 로그인/가입 페이지는 정적 SSR)
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddNeoAccountPages();   // 회원 화면 (Neo.Identity.Blazor)

// 3) 서비스 계층
builder.Services.AddHeroesApplication();
builder.Services.AddHeroesInfrastructure(builder.Configuration);

// 4) 실시간 (SignalR): 게임·앱 클라이언트에 push. IRealtimeNotifier → HeroesHub, Neo:Redis 가 있으면 Redis 백플레인
builder.Services.AddNeoRealtime<HeroesHub>(builder.Configuration);

var app = builder.Build();

// 마이그레이션 전용 실행 (쿠버네티스 Job, 배포 스크립트): DB 스키마를 올리고 종료한다.
// 여러 인스턴스가 동시에 마이그레이션하지 않도록 앱 인스턴스는 InitializeMode=None 으로 띄운다.
if (args.Contains("--migrate-only"))
{
    app.Services.GetRequiredService<DatabaseOptions>().InitializeMode = DatabaseInitializeMode.Migrate;
    await app.Services.InitializeHeroesAsync();
    return;
}

await app.Services.InitializeHeroesAsync();

app.UseNeoRequestLogging();
app.UseNeoWeb();

app.MapNeoAccountEndpoints();   // /api/account/*, /account/logout
app.MapHeroesApi();             // /api/heroes (MAUI 앱 등 외부 클라이언트용)
app.MapNeoEconomyEndpoints();   // /api/economy/me · /api/admin/economy/* (재화 · 아이템 원장)
app.MapNeoWorldCharacterEndpoints();   // /api/world/characters (월드 캐릭터)
app.MapNeoWorldEndpoints();            // /api/world/enter (존 서버 입장 티켓)
app.MapNeoHub<HeroesHub>(HeroesRealtime.HubPath);   // /hubs/heroes — 실시간 알림 (로그인 필요)
app.MapRazorComponents<App>().AddInteractiveServerRenderMode().AddNeoAccountPages();
app.MapNeoSpa("app");           // /app/* — React 화면 (clients/apps/heroes-web 빌드 결과, 선택)

app.Run();

/// <summary>통합 테스트(WebApplicationFactory)용.</summary>
public partial class Program;
