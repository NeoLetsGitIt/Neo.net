using Microsoft.EntityFrameworkCore;
using Neo.Board.Games;
using Neo.Board.Server;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Identity;
using Neo.Infrastructure;
using Neo.Realtime;
using Neo.Web;

// 보드게임 샘플 서버 — 로비(세션 만들기 · 목록 · 참여)와 게임 20종.
//   로그인(Neo.Identity 게스트) · 로비(REST) · 게임 진행(허브, 서버가 규칙 판정 · 사람마다 볼 수 있는 것만 보냄) · 끊김과 재접속 · 서버 재시작 뒤 이어 하기
Neo.Samples.ProcessSpeed.UseAllCores();
var builder = WebApplication.CreateBuilder(args);

builder.AddNeoWeb();

// 저장소에 공개된 샘플 키로는 누구나 로그인 토큰을 만들 수 있다 — 서버에 올리는 이미지(Dockerfile)는 자기 키가 없으면 켜지지 않는다
if (builder.Configuration.GetValue<bool>("Board:RequireOwnSigningKey")
    && (builder.Configuration["Neo:Jwt:SigningKey"] is not { Length: >= 32 } key || key.StartsWith("sample-only", StringComparison.Ordinal)))
    throw new InvalidOperationException("Neo__Jwt__SigningKey 환경 변수에 이 서버만의 서명 키(32자 이상 난수)를 넣으세요.");

builder.Services.AddSingleton(TimeProvider.System);
var connection = SqliteFile.ConnectionString(builder.Configuration["Board:Database"] ?? "board.db", builder.Environment.ContentRootPath);
builder.Services.AddNeoDbContext<BoardDbContext>((_, o) => o.UseSqlite(connection));

builder.Services.AddNeoInfrastructure();
builder.Services.AddNeoIdentity<NeoUser, BoardDbContext>(builder.Configuration);
builder.Services.AddNeoRealtime<BoardHub>(builder.Configuration);
var board = builder.Configuration.GetSection("Board").Get<BoardOptions>() ?? new BoardOptions();
if (board.Problem() is { } problem) throw new InvalidOperationException(problem);
builder.Services.AddSingleton(board);
builder.Services.AddSingleton<BoardGames>();
builder.Services.AddSingleton<GameRunner>();
builder.Services.AddSingleton<RoomNotifier>();
builder.Services.AddSingleton<RoomManager>();
builder.Services.AddSingleton<RoomLobby>();
builder.Services.AddHostedService<RoomStorage>();
builder.Services.AddScoped<ProfileService>();

// 게임의 값과 문구: 설정 폴더의 board-rules.json · Localization/ · web/. 서비스 중에 POST /neo/settings/reload 로 다시 읽는다 (진행 중인 판은 시작할 때의 값으로 끝난다)
var folder = builder.SettingsPath();
BoardRules.Prepare(folder).Apply();
builder.NeoSettings().Add(BoardRules.File, () => BoardRules.Prepare(folder));
builder.AddNeoTexts(typeof(BoardRules).Assembly);
builder.AddNeoWebSettings();                              // 보드게임 화면
builder.AddNeoWebSettings("cook", CookFiles.Shipped);     // 요리 게임 화면 (samples/Cook). 대전의 값과 같은 파일이다

var app = builder.Build();

await app.Services.InitializeNeoDatabaseAsync<BoardDbContext>(DatabaseInitializeMode.EnsureCreated);
await app.Services.AddMissingSqliteTablesAsync<BoardDbContext>();   // 쓰던 DB 에 새로 생긴 테이블

app.UseNeoWeb();

app.MapNeoAccountEndpoints();    // 게스트 로그인 · 토큰 갱신 · 소셜 로그인
app.MapNeoHub<BoardHub>("/" + BoardRoutes.Hub);
app.MapNeoSettings();
app.MapBoardApi();               // 내 아이디 · 게임 목록 · 세션 · 전적
app.MapNeoUserSaves<BoardDbContext>(o => { o.Slots["cook"] = 64 * 1024; o.RateLimitPolicy = "saves"; });   // 요리 게임(samples/Cook)의 혼자 하기
app.MapGet("/", () => Results.Redirect("/app/")).ExcludeFromDescription();
app.MapNeoSpa("app");            // 웹 화면 (clients/apps/board-web 빌드 결과)

app.Run();

/// <summary>WebApplicationFactory 진입점 (샘플 테스트).</summary>
public partial class Program;
