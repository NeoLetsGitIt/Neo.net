using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Neo.Chess.Server;
using Neo.Chess.Shared;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Identity;
using Neo.Infrastructure;
using Neo.Infrastructure.Redis;
using Neo.Realtime;
using Neo.Web;

// Neo Chess 샘플 서버 — 두 사람이 실시간으로 두는 체스.
//   로그인(Neo.Identity 게스트) · 방 / 빠른 대전(REST) · 수 · 기권(허브, 서버가 규칙 판정) · 재접속 후 이어 두기(수 목록이 DB 에) ·
//   중복 접속 kick · 접속자 목록(Neo.Realtime 프레즌스)
Neo.Samples.ProcessSpeed.UseAllCores();   // 백그라운드 · 최소화된 창으로 띄워도 저전력 코어에만 몰리지 않게 (Windows)
var builder = WebApplication.CreateBuilder(args);

builder.AddNeoWeb();

builder.Services.AddSingleton(TimeProvider.System);
var database = builder.Configuration["Chess:Database"] ?? "chess.db";
if (!Path.IsPathRooted(database)) database = Path.Combine(builder.Environment.ContentRootPath, database);
var connection = new SqliteConnectionStringBuilder { DataSource = database, Pooling = false, DefaultTimeout = 30 }.ToString();
builder.Services.AddNeoDbContext<ChessDbContext>((_, o) => o.UseSqlite(connection));

builder.Services.AddNeoInfrastructure();
if (builder.Configuration["Neo:Redis:ConnectionString"] is { Length: > 0 })
    builder.Services.AddNeoRedis(o => builder.Configuration.GetSection("Neo:Redis").Bind(o));   // 서버 여러 대: 프레즌스 · 요청 제한 공유
builder.Services.AddNeoIdentity<NeoUser, ChessDbContext>(builder.Configuration);
builder.Services.AddNeoRealtime<ChessHub>(builder.Configuration);
builder.Services.AddScoped<ChessService>();

var app = builder.Build();

await app.Services.InitializeNeoDatabaseAsync<ChessDbContext>(DatabaseInitializeMode.EnsureCreated);

app.UseNeoWeb();

app.MapNeoAccountEndpoints();    // 게스트 로그인 · 토큰 갱신 · 내 정보
app.MapNeoHub<ChessHub>("/" + ChessRoutes.Hub);
app.MapNeoPresenceEndpoints();   // 접속자 목록 · 수
app.MapChessApi();               // 방 · 빠른 대전 · 이어 두기

app.Run();

/// <summary>WebApplicationFactory 진입점 (샘플 테스트).</summary>
public partial class Program;
