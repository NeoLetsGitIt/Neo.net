using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration.Json;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Economy;
using Neo.Identity;
using Neo.Infrastructure;
using Neo.Infrastructure.Redis;
using Neo.Web;
using Neo.World;
using Neo.World.Auction;
using Neo.World.Characters;
using Neo.World.Entry;
using Neo.World.Guild;
using Neo.World.Mail;

namespace Neo.Wander.Server;

/// <summary>회원 · 원장 · 월드 캐릭터 · 길드 · 우편 · 경매를 한 DB 에 (EnsureCreated — 테이블이 늘면 새 DB 로: README).</summary>
public sealed class WanderDbContext(DbContextOptions<WanderDbContext> options) : NeoIdentityDbContext<NeoUser>(options)
{
    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);
        builder.AddNeoEconomy();
        builder.AddNeoWorldCharacters();
        builder.AddNeoWorldGuilds(); // M9
        builder.AddNeoWorldMail(); // M10
        builder.AddNeoWorldAuctions();
    }
}

/// <summary>
/// 샘플 서버 조립. 테스트 · 부하 측정도 이것으로 띄운다 (<paramref name="configure"/> 로 설정을 더한다).
/// <c>Wander:SplitMaps = true</c> 면 맵 2(숲) · 3(동굴 던전)을 같은 프로세스의 두 번째 존 서버(TCP 7778)로 띄운다 — 초원과 숲의 경계가 서버 사이의 경계가 된다 (심리스 — 걸어서 넘는다) (개발 · 부하 측정용, 실제로는 프로세스 · 기계를 나누고 Redis 백플레인).
/// 프로세스를 나눌 때는 <c>Wander:Role</c>: <c>Gateway</c>(게스트 로그인 · 캐릭터 · 입장 티켓만) · <c>Zone</c>(존 서버만, 맵은 <c>Wander:Maps</c>) — <c>Neo:Redis:ConnectionString</c> 과 서버 DB(<c>Wander:DatabaseProvider = SqlServer</c>)를 함께.
/// </summary>
public static class WanderServer
{
    public static async Task<WebApplication> BuildAsync(string[] args, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateBuilder(args);
        // 게임 내용은 가장 낮은 순위로 — appsettings · 환경 변수 · 명령줄이 덮어쓸 수 있다
        builder.Configuration.Sources.Insert(0, new JsonConfigurationSource { Path = "world.content.json", FileProvider = builder.Environment.ContentRootFileProvider });
        builder.AddNeoWeb();
        configure?.Invoke(builder);

        var role = builder.Configuration.GetValue("Wander:Role", WanderRole.All);
        var backplane = new InMemoryWorldBackplane();
        AddGameServices(builder.Services, builder.Configuration, builder.Environment, backplane, zones: role != WanderRole.Gateway);
        if (role != WanderRole.Zone)
        {
            builder.Services.AddNeoIdentity<NeoUser, WanderDbContext>(builder.Configuration);
            builder.Services.AddNeoWorldGateway(builder.Configuration);
        }

        builder.Services.AddSingleton<WanderStats>();
        if (role == WanderRole.Zone && builder.Configuration.GetSection("Wander:Maps").Get<ushort[]>() is { Length: > 0 } maps)
        {
            // 존 서버만: 이 프로세스가 맡을 맵 (정의는 모두 갖는다 — 대륙의 이웃 맵)
            builder.Services.PostConfigure<WorldOptions>(o => o.Maps = [.. maps]);
        }

        var split = role == WanderRole.All && builder.Configuration.GetValue<bool>("Wander:SplitMaps");
        if (split)
        {
            // 이 서버는 맵 1 만, 나머지는 두 번째 존 서버가
            builder.Services.PostConfigure<WorldOptions>(o => o.Maps = [1]);
            builder.Services.AddHostedService(sp => new SecondZoneServer(builder.Configuration, builder.Environment, backplane, sp.GetRequiredService<WanderStats>(), sp.GetRequiredService<ILogger<SecondZoneServer>>()));
        }

        var app = builder.Build();
        if (role != WanderRole.Zone)
        {
            // DB 는 게이트웨이가 만든다 (존 서버 프로세스는 게이트웨이 뒤에 띄운다)
            await app.Services.InitializeNeoDatabaseAsync<WanderDbContext>(DatabaseInitializeMode.EnsureCreated);
        }

        if (!UsesSqlServer(builder.Configuration))
        {
            await UseWriteAheadLogAsync(app.Services);
        }

        var stats = app.Services.GetRequiredService<WanderStats>();
        stats.Start();
        if (app.Services.GetService<WorldEntryHost>() is { } host)
        {
            stats.Watch(host); // 거래 반영 시간 · 퀘스트 완료 (M8), 길드 금고 · 창고 반영 시간 (M9), 우편 · 경매 (M10)
        }

        app.UseNeoWeb();
        if (role != WanderRole.Gateway)
        {
            app.UseNeoWorld();               // WebSocket /world (원시 TCP 는 Neo:World:TcpPort)
        }

        if (role != WanderRole.Zone)
        {
            app.MapNeoAccountEndpoints();        // 게스트 로그인 · 토큰 갱신 · 내 정보
            app.MapNeoWorldCharacterEndpoints(); // 캐릭터 목록 · 만들기 · 지우기 · 지갑(원장)
            app.MapNeoWorldEndpoints();          // 입장 티켓
        }

        app.MapWanderStats();                // 틱 p50 · p99 · 송신량 · CPU · 메모리 (봇 · 부하 측정)
        return app;
    }

    private static bool UsesSqlServer(IConfiguration configuration)
        => string.Equals(configuration["Wander:DatabaseProvider"], "SqlServer", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// SQLite 를 WAL 모드로 (파일에 남는 설정 — 한 번이면 된다): 읽기가 쓰기를 기다리지 않고, 커밋이 가볍다.
    /// 게스트 가입 · 캐릭터 읽기 · 지연 저장 · 원장 반영이 한꺼번에 몰리는 봇 부하에서 "database is locked" 를 크게 줄인다.
    /// </summary>
    private static async Task UseWriteAheadLogAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<WanderDbContext>();
        await db.Database.ExecuteSqlRawAsync("PRAGMA journal_mode=WAL;");
    }

    /// <summary>존 서버에 필요한 것: DB(파일 SQLite 또는 SQL Server) · 원장 · 캐릭터 · 월드(입장 · 저장) · 백플레인. 게이트웨이만이면 <paramref name="zones"/> = false.</summary>
    internal static void AddGameServices(IServiceCollection services, IConfiguration configuration, IHostEnvironment environment, InMemoryWorldBackplane backplane, bool zones = true)
    {
        if (UsesSqlServer(configuration))
        {
            // 프로세스 여럿 · 대량 접속 (부하 측정): ConnectionStrings:Wander
            var sqlServer = configuration.GetConnectionString("Wander")
                ?? throw new InvalidOperationException("Wander:DatabaseProvider = SqlServer 이면 ConnectionStrings:Wander 가 필요합니다.");
            services.AddNeoDbContext<WanderDbContext>((_, o) => o.UseSqlServer(sqlServer));
        }
        else
        {
            var database = configuration["Wander:Database"] ?? "wander.db";
            if (!Path.IsPathRooted(database))
            {
                database = Path.Combine(environment.ContentRootPath, database);
            }

            // 연결 풀은 끈다 — 같은 행에 동시 쓰기가 몰릴 때의 SQLite 풀 문제 (ARCHITECTURE §5.6)
            var connection = new SqliteConnectionStringBuilder { DataSource = database, Pooling = false, DefaultTimeout = 30 }.ToString();
            services.AddNeoDbContext<WanderDbContext>((_, o) => o.UseSqlite(connection));
        }

        services.AddNeoInfrastructure();
        services.AddNeoEconomy<WanderDbContext>(configuration);
        services.AddNeoWorldCharacters<WanderDbContext>();
        services.AddNeoWorldGuilds<WanderDbContext>(); // 길드 (M9) — 게이트웨이는 길드에 있는 캐릭터를 지우지 않는다
        services.AddNeoWorldAuctions<WanderDbContext>(); // 우편 · 경매장 (M10) — 게이트웨이는 맡긴 것이 있는 캐릭터를 지우지 않는다
        if (zones)
        {
            services.Configure<WanderChatOptions>(configuration.GetSection("Wander:Chat"));
            services.AddNeoWorld(configuration).AddPersistence().UseChatFilter<WanderChatFilter>(); // 채팅: 주변 · 존 · 귓속말 (서버 간)
        }
        if (configuration["Neo:Redis:ConnectionString"] is { Length: > 0 })
        {
            services.AddNeoRedis(o => configuration.GetSection("Neo:Redis").Bind(o));
            services.UseRedisWorldBackplane(); // 서버 여러 대 (프로세스 · 기계)
        }
        else
        {
            services.UseWorldBackplane(backplane); // 같은 프로세스의 존 서버끼리
        }
    }
}

/// <summary>프로세스가 맡는 일 (<c>Wander:Role</c>).</summary>
public enum WanderRole
{
    /// <summary>게이트웨이 + 존 서버 (기본, <c>Wander:SplitMaps</c> 면 두 번째 존 서버도 같은 프로세스에).</summary>
    All,

    /// <summary>게스트 로그인 · 캐릭터 API · 입장 티켓만 (존 서버 없음).</summary>
    Gateway,

    /// <summary>존 서버만 (맵 <c>Wander:Maps</c>, 티켓은 Redis 백플레인으로).</summary>
    Zone,
}

/// <summary>같은 프로세스의 두 번째 존 서버 (맵 2, TCP <c>Wander:SecondTcpPort</c> · WebSocket <c>Wander:SecondHttpUrl</c>).</summary>
internal sealed class SecondZoneServer(IConfiguration configuration, IHostEnvironment environment, InMemoryWorldBackplane backplane, WanderStats stats, ILogger<SecondZoneServer> logger) : IHostedService
{
    private WebApplication? _app;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var http = configuration["Wander:SecondHttpUrl"] ?? "http://localhost:5091";
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { EnvironmentName = environment.EnvironmentName, ContentRootPath = environment.ContentRootPath });
        builder.Configuration.AddConfiguration(configuration);
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["urls"] = http,
            ["Neo:World:TcpPort"] = configuration["Wander:SecondTcpPort"] ?? "7778",
            // UDP 이동 채널을 켰으면 두 번째 서버는 바로 다음 포트
            ["Neo:World:Udp:Port"] = configuration.GetValue("Neo:World:Udp:Port", 0) is > 0 and var udp ? (udp + 1).ToString(System.Globalization.CultureInfo.InvariantCulture) : "0",
            ["Neo:World:Udp:PublicPort"] = "0",
            ["Neo:World:Entry:ServerId"] = (configuration["Neo:World:Entry:ServerId"] ?? "zone-1") + "-b",
            ["Neo:World:Entry:PublicWebSocketUrl"] = http.Replace("http://", "ws://", StringComparison.Ordinal).TrimEnd('/') + "/world",
        });
        AddGameServicesFor(builder);
        builder.Services.PostConfigure<WorldOptions>(o => o.Maps = [.. o.Zones.Select(z => z.MapId).Where(m => m != 1)]);
        _app = builder.Build();
        _app.UseNeoWorld();
        stats.Watch(_app.Services.GetRequiredService<WorldEntryHost>()); // 이 서버의 거래 · 퀘스트 · 길드 · 창고도 같은 수치에
        await _app.StartAsync(cancellationToken);
        logger.LogInformation("두 번째 존 서버(맵 2) 시작: TCP {Port}, {Http}", configuration["Wander:SecondTcpPort"] ?? "7778", http);
    }

    private void AddGameServicesFor(WebApplicationBuilder builder)
        => WanderServer.AddGameServices(builder.Services, builder.Configuration, builder.Environment, backplane);

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_app is not null)
        {
            await _app.StopAsync(cancellationToken);
            await _app.DisposeAsync();
        }
    }
}
