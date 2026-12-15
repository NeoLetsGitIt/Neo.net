using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Neo.Clicker.Contracts;
using Neo.Clicker.Server;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Economy;
using Neo.Identity;
using Neo.Infrastructure;
using Neo.Infrastructure.Redis;
using Neo.Realtime;
using Neo.Web;

// Neo Clicker 샘플 서버 — 프레임워크 기능만으로 만든 작은 게임 서버.
//   게스트 로그인(Neo.Identity) · 실시간 허브(Neo.Realtime: 접속자 목록 · 수 · 접속 / 퇴장 알림 · 중복 접속 kick) · 재화 원장(Neo.Economy) · 요청 제한 · 멱등 키(Neo.Web)
var builder = WebApplication.CreateBuilder(args);

builder.AddNeoWeb();

var database = builder.Configuration["Clicker:Database"] ?? "clicker.db";
if (!Path.IsPathRooted(database)) database = Path.Combine(builder.Environment.ContentRootPath, database);
var connection = new SqliteConnectionStringBuilder { DataSource = database, Pooling = false, DefaultTimeout = 30 }.ToString();
builder.Services.AddNeoDbContext<ClickerDbContext>((_, o) => o.UseSqlite(connection));

builder.Services.AddNeoInfrastructure();
if (builder.Configuration["Neo:Redis:ConnectionString"] is { Length: > 0 })
    builder.Services.AddNeoRedis(o => builder.Configuration.GetSection("Neo:Redis").Bind(o));   // 서버 여러 대: 프레즌스 · 요청 제한 · 멱등 키 공유
builder.Services.AddNeoIdentity<NeoUser, ClickerDbContext>(builder.Configuration);
builder.Services.AddNeoRealtime<ClickerHub>(builder.Configuration);
builder.Services.AddNeoEconomy<ClickerDbContext>(builder.Configuration);

var app = builder.Build();

await app.Services.InitializeNeoDatabaseAsync<ClickerDbContext>(DatabaseInitializeMode.EnsureCreated);

app.UseNeoWeb();

app.MapNeoAccountEndpoints();    // 게스트 로그인 · 토큰 갱신 · 내 정보
app.MapNeoEconomyEndpoints();    // 내 지갑 · 원장
app.MapNeoHub<ClickerHub>("/" + ClickerRoutes.Hub);
app.MapNeoPresenceEndpoints();   // 접속자 목록 · 수 (서버가 여러 대여도 같은 값)
app.MapClickerApi();             // 상점 · 클릭 · 구매

app.Run();

/// <summary>WebApplicationFactory 진입점 (샘플 테스트).</summary>
public partial class Program;
