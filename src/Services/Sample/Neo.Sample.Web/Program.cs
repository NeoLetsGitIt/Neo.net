using Neo.Data;
using Neo.Sample.Application;
using Neo.Sample.Infrastructure;
using Neo.Web;

var builder = WebApplication.CreateBuilder(args);

// 1) 프레임워크 공통 웹 구성 (예외 처리, 현재 사용자, Swagger, 헬스 체크 ...)
builder.AddNeoWeb();
builder.Services.AddNeoControllersWithViews();

// 2) 서비스 계층 등록: Application(유스케이스) → Infrastructure(저장소 선택)
builder.Services.AddSampleApplication();
builder.Services.AddSampleInfrastructure(builder.Configuration);

// JWT 를 쓰려면 appsettings 에 Neo:Jwt 를 설정하고 아래 주석을 해제한다.
// builder.Services.AddNeoJwtAuthentication(builder.Configuration);

var app = builder.Build();

// 마이그레이션 전용 실행 (쿠버네티스 Job, 배포 스크립트): DB 스키마를 올리고 종료한다.
if (args.Contains("--migrate-only"))
{
    app.Services.GetRequiredService<DatabaseOptions>().InitializeMode = DatabaseInitializeMode.Migrate;
    await app.Services.InitializeSampleDatabaseAsync();
    return;
}

await app.Services.InitializeSampleDatabaseAsync();

// 3) 표준 미들웨어 파이프라인 + 라우팅
app.UseNeoWeb();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");

app.Run();

/// <summary>통합 테스트(WebApplicationFactory)에서 참조하기 위한 선언.</summary>
public partial class Program;
