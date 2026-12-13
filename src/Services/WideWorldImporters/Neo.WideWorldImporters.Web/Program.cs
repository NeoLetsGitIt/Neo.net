using Neo.WideWorldImporters.Application;
using Neo.WideWorldImporters.Infrastructure;
using Neo.WideWorldImporters.Web.Api;
using Neo.WideWorldImporters.Web.Components;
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

// 3) 서비스 계층 — 업무 DB 는 기존 WideWorldImporters, 회원은 별도 DB (AdventureWorks 샘플과 공유)
builder.Services.AddWideWorldImportersApplication();
builder.Services.AddWideWorldImportersInfrastructure(builder.Configuration);

var app = builder.Build();

await app.Services.InitializeWideWorldImportersAsync();

app.UseNeoRequestLogging();
app.UseNeoWeb();

app.MapNeoAccountEndpoints();       // /api/account/*, /account/logout
app.MapWideWorldImportersApi();     // /api/stock-items (React·Expo·MAUI 앱용)
app.MapRazorComponents<App>().AddInteractiveServerRenderMode().AddNeoAccountPages();
app.MapNeoSpa("app");               // /app/* — React 화면 (clients/apps/wideworldimporters-web 빌드 결과, 선택)

app.Run();

/// <summary>통합 테스트(WebApplicationFactory)용.</summary>
public partial class Program;
