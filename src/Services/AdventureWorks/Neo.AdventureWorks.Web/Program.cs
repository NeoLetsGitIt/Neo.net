using Neo.AdventureWorks.Application;
using Neo.AdventureWorks.Infrastructure;
using Neo.AdventureWorks.Web.Api;
using Neo.AdventureWorks.Web.Components;
using Neo.Identity;
using Neo.Identity.Blazor;
using Neo.Observability;
using Neo.Web;

var builder = WebApplication.CreateBuilder(args);

// 1) 공통: 로그/추적/메트릭 → 웹 기본 구성
builder.AddNeoObservability();
builder.AddNeoWeb(o => o.ErrorPagePath = "/Error");

// 2) Blazor (페이지별로 대화형 렌더링 선택, 로그인/가입 페이지는 정적 SSR)
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddNeoAccountPages();   // 회원 화면 (Neo.Identity.Blazor)

// 3) 서비스 계층 — 업무 DB 는 기존 AdventureWorks2017, 회원은 별도 DB
builder.Services.AddAdventureWorksApplication();
builder.Services.AddAdventureWorksInfrastructure(builder.Configuration);

var app = builder.Build();

await app.Services.InitializeAdventureWorksAsync();

app.UseNeoRequestLogging();
app.UseNeoWeb();

app.MapNeoAccountEndpoints();       // /api/account/*, /account/logout
app.MapAdventureWorksApi();         // /api/products (React·Expo·MAUI 앱용)
app.MapRazorComponents<App>().AddInteractiveServerRenderMode().AddNeoAccountPages();
app.MapNeoSpa("app");               // /app/* — React 화면 (clients/apps/adventureworks-web 빌드 결과, 선택)

app.Run();

/// <summary>통합 테스트(WebApplicationFactory)용.</summary>
public partial class Program;
