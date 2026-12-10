using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Neo.Data;
using Neo.Data.EntityFramework;
#if (useSample)
using Neo.Data.Repositories;
#endif
using Neo.Identity;
using Neo.Infrastructure;
using Neo.Infrastructure.RabbitMQ;
using Neo.Infrastructure.Redis;
using Neo.Infrastructure.Smtp;
#if (useSample)
using Neo.Starter.Domain;
#endif
using Neo.Starter.Infrastructure.Persistence;

namespace Neo.Starter.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// 저장소와 외부 서비스를 설정에 따라 연결한다 (Heroes 서비스와 같은 규칙).
    /// Neo:Database(SqlServer / MariaDb / PostgreSql / MySql / SqliteMemory), Neo:Redis, Neo:RabbitMq, Neo:Smtp — 섹션이 없으면 개발용 기본 구현.
    /// </summary>
    public static IServiceCollection AddStarterInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // DB 공급자 선택 (Neo.Data.Providers): 마이그레이션은 공급자마다 Neo.Starter.Migrations.<엔진> 어셈블리
        var db = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new DatabaseOptions();
        services.AddNeoDatabase<StarterDbContext>(db, MigrationAssemblies.ByConvention("Neo.Starter.Migrations"));

        services.AddNeoIdentity<NeoUser, StarterDbContext>(configuration);
#if (useModelProcs)

        // model/Starter 에서 생성한 저장 프로시저 저장소 — 위 EF 등록이 만든 기본 연결을 쓴다.
        // 테이블 · 프로시저는 EF 마이그레이션이 아니라 생성 SQL (database/Starter) 로 배포한다. SqliteMemory 에서는 부를 수 없다.
        services.AddSingleton(new StarterDataSource(DbConnectionNames.Default));
        services.AddStarterGeneratedInfrastructure();
#elif (useModelEf)

        // model/Starter 에서 생성한 EF 저장소 — 위의 StarterDbContext 를 쓴다 (생성한 엔티티 구성은 DbContext 가 이 어셈블리에서 찾는다).
        // 테이블은 EF 마이그레이션 (Neo.Starter.Migrations.*) 이 만든다.
        services.AddStarterGeneratedInfrastructure();
#endif

        var handlers = typeof(Application.DependencyInjection).Assembly;
        services.AddNeoInfrastructure(handlerAssemblies: handlers);

        if (configuration.GetSection(RedisOptions.SectionName).Exists())
            services.AddNeoRedis(o => configuration.GetSection(RedisOptions.SectionName).Bind(o));

        if (configuration.GetSection(RabbitMqOptions.SectionName).Exists())
            services.AddNeoRabbitMq(o => configuration.GetSection(RabbitMqOptions.SectionName).Bind(o), handlers);

        if (configuration.GetSection(SmtpOptions.SectionName).Exists())
            services.AddNeoSmtpEmail(o => configuration.GetSection(SmtpOptions.SectionName).Bind(o));

        return services;
    }

#if (useSample)
    /// <summary>DB 생성/마이그레이션, 역할, 예시 데이터를 준비한다.</summary>
#else
    /// <summary>DB 생성/마이그레이션, 역할을 준비한다.</summary>
#endif
    public static async Task InitializeStarterAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        var db = services.GetRequiredService<DatabaseOptions>();
        await services.InitializeNeoDatabaseAsync<StarterDbContext>(db.InitializeMode, cancellationToken);
        await services.EnsureRolesAsync("Admin");

#if (useSample)
        if (!db.Seed) return;

        await using var scope = services.CreateAsyncScope();
        var items = scope.ServiceProvider.GetRequiredService<IRepository<Item, int>>();
        if (await items.AnyAsync(cancellationToken: cancellationToken)) return;

        await items.AddAsync(Item.Create("First item", "Created by the neo-service template."), cancellationToken);
        await scope.ServiceProvider.GetRequiredService<IUnitOfWork>().SaveChangesAsync(cancellationToken);
#else
        // 처음 데이터(기본 코드 · 예시 행)가 필요하면 여기서 넣는다: if (!db.Seed) return; 다음에 저장소로 비어 있을 때만 추가
#endif
    }
}
