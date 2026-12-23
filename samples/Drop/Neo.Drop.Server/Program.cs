using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Drop.Server;
using Neo.Economy;
using Neo.Identity;
using Neo.Infrastructure;
using Neo.Infrastructure.Redis;
using Neo.Realtime;
using Neo.Web;

// Neo Drop 샘플 서버 — 낙하 블록 퍼즐.
//   게스트 로그인(Neo.Identity) · 점수 제출(서버가 입력 기록을 다시 두어 검증, 멱등 키 · 요청 제한 — Neo.Web) · 전체 / 일간 랭킹 ·
//   플레이 보상 coin(Neo.Economy) · 접속자 수(Neo.Realtime 프레즌스) · 순위 변경 알림
Neo.Samples.ProcessSpeed.UseAllCores();   // 백그라운드 · 최소화된 창으로 띄워도 저전력 코어에만 몰리지 않게 (Windows)
var builder = WebApplication.CreateBuilder(args);

builder.AddNeoWeb();

builder.Services.Configure<DropOptions>(builder.Configuration.GetSection("Drop"));
builder.Services.AddSingleton(TimeProvider.System);

var database = builder.Configuration["Drop:Database"] ?? "drop.db";
if (!Path.IsPathRooted(database)) database = Path.Combine(builder.Environment.ContentRootPath, database);
var connection = new SqliteConnectionStringBuilder { DataSource = database, Pooling = false, DefaultTimeout = 30 }.ToString();
builder.Services.AddNeoDbContext<DropDbContext>((_, o) => o.UseSqlite(connection));

builder.Services.AddNeoInfrastructure();
if (builder.Configuration["Neo:Redis:ConnectionString"] is { Length: > 0 })
    builder.Services.AddNeoRedis(o => builder.Configuration.GetSection("Neo:Redis").Bind(o));   // 서버 여러 대: 프레즌스 · 요청 제한 · 멱등 키 공유
builder.Services.AddNeoIdentity<NeoUser, DropDbContext>(builder.Configuration);
builder.Services.AddNeoRealtime<DropHub>(builder.Configuration);
builder.Services.AddNeoEconomy<DropDbContext>(builder.Configuration);

var app = builder.Build();

await app.Services.InitializeNeoDatabaseAsync<DropDbContext>(DatabaseInitializeMode.EnsureCreated);

// Cocos 웹 빌드가 있으면 / 에서 내준다 (API 와 같은 주소 — CORS 불필요)
if (builder.Configuration["Drop:ClientPath"] is { Length: > 0 } clientPath)
{
    var full = Path.GetFullPath(Path.Combine(builder.Environment.ContentRootPath, clientPath));
    if (Directory.Exists(full))
    {
        var files = new PhysicalFileProvider(full);
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = files });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = files });
    }
}

app.UseNeoWeb();

app.MapNeoAccountEndpoints();    // 게스트 로그인 · 토큰 갱신 · 내 정보
app.MapNeoEconomyEndpoints();    // 내 지갑 · 원장
app.MapNeoHub<DropHub>("/" + DropRoutes.Hub);
app.MapNeoPresenceEndpoints();   // 접속자 수 · 목록
app.MapDropApi();                // 새 판 · 결과 제출 · 순위표

app.Run();

/// <summary>WebApplicationFactory 진입점 (샘플 테스트).</summary>
public partial class Program;
