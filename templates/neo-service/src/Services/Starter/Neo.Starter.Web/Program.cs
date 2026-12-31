using Neo.Data;
using Neo.Identity;
using Neo.Observability;
using Neo.Starter.Application;
using Neo.Starter.Infrastructure;
#if (useSample)
using Neo.Starter.Web.Api;
#endif
using Neo.Starter.Web;
#if (useBlazor)
using Neo.Identity.Blazor;
using Neo.Starter.Web.Components;
#endif
using Neo.Web;

var builder = WebApplication.CreateBuilder(args);

// 1) 공통: 로그/추적/메트릭 → 웹 기본 구성 (ProblemDetails, 다국어, Swagger, 인증)
builder.AddNeoObservability();
#if (useBlazor)
builder.AddNeoWeb(o => o.ErrorPagePath = "/Error");

// 2) Blazor (목록·편집은 대화형 서버 렌더링). 회원 화면(로그인·가입·2단계 인증·계정 관리)은 Neo.Identity.Blazor (정적 SSR)
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddNeoAccountPages();
#else
builder.AddNeoWeb(o => o.ErrorPagePath = null);   // 서버에 오류 화면이 없다 — 모든 예외를 ProblemDetails 로
#endif

// 3) 업무 값 (rules.json) 과 서비스 계층
builder.AddNeoRules<StarterRules>();
builder.Services.AddStarterApplication();
builder.Services.AddStarterInfrastructure(builder.Configuration);
builder.AddNeoTexts();          // 설정 폴더(settings/)에서 고친 문구가 이긴다
#if (useReact)
builder.AddNeoWebSettings();    // 화면이 열릴 때 받아 갈 문구
#endif

var app = builder.Build();

// 마이그레이션 전용 실행 (쿠버네티스 Job, 배포 스크립트): DB 스키마를 올리고 종료한다.
if (args.Contains("--migrate-only"))
{
    app.Services.GetRequiredService<DatabaseOptions>().InitializeMode = DatabaseInitializeMode.Migrate;
    await app.Services.InitializeStarterAsync();
    return;
}

await app.Services.InitializeStarterAsync();

app.UseNeoRequestLogging();
app.UseNeoWeb();

app.MapNeoSettings();           // POST /neo/settings/reload — 값 · 문구를 서비스 중에 다시 읽기 (이 컴퓨터에서만)
app.MapNeoAccountEndpoints();   // /api/account/* (쿠키 로그인·JWT 발급·회원 가입 …)
#if (useSample)
app.MapItemsApi();              // /api/items
#if (useModel)
app.MapNoteApi();               // /api/starter/notes — model/Starter 에서 생성 (Generated/)
app.MapStarterActions();        // /api/starter/notes/count — model/Starter 의 액션 (구현: Application/StarterActions.cs)
#endif
#elif (useModel)
// model/Starter 에 엔티티를 더하고 생성하면 Generated/ 에 <엔티티>Api 가 생긴다. 여기서 등록한다: app.Map<엔티티>Api();
#else
// 서비스 API 를 여기서 등록한다 (예: app.MapGroup("api/starter").MapGet(...)). 엔티티 모델로 만들려면 scripts/new-service.ps1 -Model
#endif
#if (useBlazor)
app.MapRazorComponents<App>().AddInteractiveServerRenderMode().AddNeoAccountPages();
#endif
#if (useReact)
app.MapNeoSpa("app");           // /app/* — React 화면 (clients/apps/starter-web 빌드 결과)
app.MapGet("/", () => Results.Redirect("/app/")).ExcludeFromDescription();
#endif

app.Run();

/// <summary>통합 테스트(WebApplicationFactory)용.</summary>
public partial class Program;
