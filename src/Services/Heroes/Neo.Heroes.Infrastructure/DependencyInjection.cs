using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Neo.Data;
using Neo.Data.EntityFramework;
using Neo.Data.Files;
using Neo.Data.Files.Azure;
using Neo.Data.Files.S3;
using Neo.Data.InMemory;
using Neo.Data.MariaDB;
using Neo.Data.MySql;
using Neo.Data.PostgreSql;
using Neo.Data.Repositories;
using Neo.Data.SqlServer;
using Neo.Data.Outbox;
using Neo.Economy;
using Neo.Heroes.Domain;
using Neo.Heroes.Infrastructure.Persistence;
using Neo.Identity;
using Neo.Infrastructure;
using Neo.Infrastructure.RabbitMQ;
using Neo.Infrastructure.Redis;
using Neo.Infrastructure.Smtp;

namespace Neo.Heroes.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// 저장소와 외부 서비스를 설정에 따라 연결한다. 섹션이 없으면 개발용 기본 구현을 쓴다.
    /// <list type="bullet">
    /// <item>Neo:Database  — SqlServer / MariaDb / PostgreSql / MySql / SqliteMemory (회원 기능 때문에 EF 공급자만 지원)</item>
    /// <item>Neo:Redis     — 있으면 캐시·분산 잠금을 Redis 로</item>
    /// <item>Neo:RabbitMq  — 있으면 통합 이벤트를 RabbitMQ 로</item>
    /// <item>Neo:Smtp      — 있으면 메일을 SMTP 로 (없으면 로그만)</item>
    /// <item>Neo:Storage   — Provider: Local / AzureBlob / S3</item>
    /// </list>
    /// </summary>
    public static IServiceCollection AddHeroesInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var db = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new DatabaseOptions();
        services.AddSingleton(db);

        switch (db.Provider)
        {
            case DbProvider.SqlServer:
                services.AddNeoSqlServer<HeroesDbContext>(Require(db), b => b.MigrationsAssembly(MigrationAssemblies.SqlServer));
                break;
            case DbProvider.MariaDb:
                services.AddNeoMariaDb<HeroesDbContext>(Require(db), db.ServerVersion ?? "10.11", b => b.MigrationsAssembly(MigrationAssemblies.MariaDb));
                break;
            case DbProvider.PostgreSql:
                services.AddNeoPostgreSql<HeroesDbContext>(Require(db), b => b.MigrationsAssembly(MigrationAssemblies.PostgreSql));
                break;
            case DbProvider.MySql:
                services.AddNeoMySql<HeroesDbContext>(Require(db), db.ServerVersion ?? "8.4", b => b.MigrationsAssembly(MigrationAssemblies.MySql));
                break;
            case DbProvider.SqliteMemory:
                services.AddNeoSqliteMemory<HeroesDbContext>(db.DatabaseName);
                break;
            default:
                throw new NotSupportedException($"Heroes 서비스는 회원 기능(EF Core) 때문에 {db.Provider} 공급자를 지원하지 않습니다.");
        }

        services.AddNeoIdentity<NeoUser, HeroesDbContext>(configuration);

        var handlers = typeof(Application.DependencyInjection).Assembly;
        services.AddNeoInfrastructure(handlerAssemblies: handlers);
        services.AddNeoEconomy<HeroesDbContext>(configuration);   // Neo:Economy — 재화 · 아이템 원장
        services.AddNeoOutbox<HeroesDbContext>(configuration);    // Neo:Outbox — 아웃박스 → IEventBus

        // 월드 게이트웨이 (Neo:World) — 캐릭터 목록 · 만들기 · 지우기, 입장 티켓. 존 서버가 여러 대면 Redis 백플레인
        services.AddNeoWorldGateway(configuration);
        services.AddNeoWorldCharacters<HeroesDbContext>();
        services.AddNeoWorldGuilds<HeroesDbContext>();   // 길드에 있는 캐릭터는 지우지 않는다
        services.AddNeoWorldAuctions<HeroesDbContext>(); // 우편 · 경매장 (M10) — 캐릭터를 지우기 전에 맡긴 것이 없는지 본다

        if (configuration.GetSection(RedisOptions.SectionName).Exists())
        {
            services.AddNeoRedis(o => configuration.GetSection(RedisOptions.SectionName).Bind(o));
            services.UseRedisWorldBackplane();
        }

        if (configuration.GetSection(RabbitMqOptions.SectionName).Exists())
            services.AddNeoRabbitMq(o => configuration.GetSection(RabbitMqOptions.SectionName).Bind(o), handlers);

        if (configuration.GetSection(SmtpOptions.SectionName).Exists())
            services.AddNeoSmtpEmail(o => configuration.GetSection(SmtpOptions.SectionName).Bind(o));

        AddFileStorage(services, configuration);
        return services;
    }

    private static void AddFileStorage(IServiceCollection services, IConfiguration configuration)
    {
        var storage = configuration.GetSection("Neo:Storage");
        switch (storage["Provider"])
        {
            case "AzureBlob":
                services.AddNeoAzureBlobFileStore(o => storage.GetSection("AzureBlob").Bind(o));
                break;
            case "S3":
                services.AddNeoS3FileStore(o => storage.GetSection("S3").Bind(o));
                break;
            default:
                services.AddNeoFileStore(o => o.RootPath = storage["Local:RootPath"] ?? "App_Data/files");
                break;
        }
    }

    /// <summary>DB 생성/마이그레이션, 역할, 참조 데이터(코믹스)와 샘플 히어로를 준비한다.</summary>
    public static async Task InitializeHeroesAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var db = services.GetRequiredService<DatabaseOptions>();
        await services.InitializeNeoDatabaseAsync<HeroesDbContext>(db.InitializeMode, cancellationToken);
        await services.EnsureRolesAsync("Admin");

        if (!db.Seed) return;

        await using var scope = services.CreateAsyncScope();
        var comics = scope.ServiceProvider.GetRequiredService<IRepository<Comic, int>>();
        if (await comics.AnyAsync(cancellationToken: cancellationToken)) return;

        await comics.AddAsync(new Comic(1, "Marvel"), cancellationToken);
        await comics.AddAsync(new Comic(2, "DC"), cancellationToken);

        var heroes = scope.ServiceProvider.GetRequiredService<IRepository<Hero, int>>();
        await heroes.AddAsync(Hero.Create("Spider-Man", "Peter", "Parker", 1), cancellationToken);
        await heroes.AddAsync(Hero.Create("Iron Man", "Tony", "Stark", 1), cancellationToken);
        await heroes.AddAsync(Hero.Create("Batman", "Bruce", "Wayne", 2), cancellationToken);
        await heroes.AddAsync(Hero.Create("Wonder Woman", "Diana", "Prince", 2), cancellationToken);

        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);
    }

    private static string Require(DatabaseOptions db)
        => string.IsNullOrWhiteSpace(db.ConnectionString)
            ? throw new InvalidOperationException($"{DatabaseOptions.SectionName}:ConnectionString 이 필요합니다 ({db.Provider}).")
            : db.ConnectionString;
}
