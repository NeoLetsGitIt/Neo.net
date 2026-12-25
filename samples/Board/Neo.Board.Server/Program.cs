using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Neo.Board.Server;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Identity;
using Neo.Infrastructure;
using Neo.Realtime;
using Neo.Web;

// 보드게임 샘플 서버 — 로비(세션 만들기 · 목록 · 참여)와 게임 10종.
//   로그인(Neo.Identity 게스트) · 로비(REST) · 게임 진행(허브, 서버가 규칙 판정 · 사람마다 볼 수 있는 것만 보냄) · 끊김과 재접속 · 서버 재시작 뒤 이어 하기
Neo.Samples.ProcessSpeed.UseAllCores();
var builder = WebApplication.CreateBuilder(args);

builder.AddNeoWeb();

builder.Services.AddSingleton(TimeProvider.System);
var database = builder.Configuration["Board:Database"] ?? "board.db";
if (!Path.IsPathRooted(database)) database = Path.Combine(builder.Environment.ContentRootPath, database);
var connection = new SqliteConnectionStringBuilder { DataSource = database, Pooling = false, DefaultTimeout = 30 }.ToString();
builder.Services.AddNeoDbContext<BoardDbContext>((_, o) => o.UseSqlite(connection));

builder.Services.AddNeoInfrastructure();
builder.Services.AddNeoIdentity<NeoUser, BoardDbContext>(builder.Configuration);
builder.Services.AddNeoRealtime<BoardHub>(builder.Configuration);
builder.Services.AddSingleton<BoardGames>();
builder.Services.AddSingleton<RoomManager>();
builder.Services.AddHostedService<RoomStorage>();
builder.Services.AddScoped<ProfileService>();

var app = builder.Build();

await app.Services.InitializeNeoDatabaseAsync<BoardDbContext>(DatabaseInitializeMode.EnsureCreated);

app.UseNeoWeb();

app.MapNeoAccountEndpoints();    // 게스트 로그인 · 토큰 갱신
app.MapNeoHub<BoardHub>("/" + BoardRoutes.Hub);
app.MapBoardApi();               // 내 아이디 · 게임 목록 · 세션
app.MapGet("/", () => Results.Redirect("/app/")).ExcludeFromDescription();
app.MapNeoSpa("app");            // 웹 화면 (clients/apps/board-web 빌드 결과)

app.Run();

/// <summary>WebApplicationFactory 진입점 (샘플 테스트).</summary>
public partial class Program;
