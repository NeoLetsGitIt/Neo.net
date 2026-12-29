using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Neo.Dba.Web.Components;
using Neo.Dba.Web.Dba;
using Neo.Observability;
using Neo.Web;
using Neo.Web.Security;

var builder = WebApplication.CreateBuilder(args);

builder.AddNeoObservability();
builder.AddNeoWeb(o => o.ErrorPagePath = "/Error");

// 회원 없이 비밀번호 하나로 잠근다. 여러 사람이 쓰게 되면 Neo.Identity 로 바꾼다
builder.AddNeoSharedPassword();
builder.Services.AddSingleton<IAuthorizationMiddlewareResultHandler, LoginRedirectHandler>();

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();

builder.Services.Configure<DbaOptions>(builder.Configuration.GetSection(DbaOptions.SectionName));
builder.Services.AddSingleton<DbaServers>();
builder.Services.AddSingleton<ProcedureCatalog>();
builder.Services.AddSingleton<HealthReader>();
builder.Services.AddSingleton<MaintenanceRunner>();
builder.Services.AddHostedService<HealthCollector>();

var app = builder.Build();

app.UseNeoRequestLogging();
app.UseNeoWeb();

app.MapNeoSharedPassword();   // POST /api/login
app.MapPost("/logout", async (HttpContext http) =>
{
    await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.LocalRedirect("/login");
});
// 화면뿐 아니라 회로(_blazor) 연결도 로그인해야 열린다. 로그인 · 오류 화면만 [AllowAnonymous]
app.MapRazorComponents<App>().AddInteractiveServerRenderMode().RequireAuthorization(SharedPassword.Policy);

app.Run();

/// <summary>통합 테스트(WebApplicationFactory)용.</summary>
public partial class Program;
