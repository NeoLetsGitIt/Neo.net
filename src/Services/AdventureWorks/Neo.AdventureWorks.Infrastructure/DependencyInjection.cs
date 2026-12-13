using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Neo.AdventureWorks.Application;
using Neo.AdventureWorks.Infrastructure.Persistence;
using Neo.Data;
using Neo.Data.Sql;
using Neo.Data.SqlServer;
using Neo.Infrastructure;
using Neo.Samples.Common;

namespace Neo.AdventureWorks.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// 업무 DB: 이미 있는 AdventureWorks2017 (Neo:Database:ConnectionString). 스키마는 만들거나 바꾸지 않는다 — 마이그레이션 없음.
    /// 회원 DB: Neo:IdentityDatabase (기본 NeoSamplesIdentity, 없으면 만든다).
    /// </summary>
    public static IServiceCollection AddAdventureWorksInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var db = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new DatabaseOptions();
        if (string.IsNullOrWhiteSpace(db.ConnectionString))
            throw new InvalidOperationException($"{DatabaseOptions.SectionName}:ConnectionString 에 AdventureWorks2017 연결 문자열이 필요합니다.");

        services.AddNeoSqlServer<AdventureWorksDbContext>(db.ConnectionString);
        services.AddSampleIdentity(configuration);
        services.AddNeoInfrastructure(handlerAssemblies: typeof(Application.DependencyInjection).Assembly);
        services.AddScoped<IProductReferences, SqlProductReferences>();
        return services;
    }

    public static Task InitializeAdventureWorksAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
        => services.InitializeSampleIdentityAsync(cancellationToken);

    private sealed class SqlProductReferences : IProductReferences
    {
        private readonly ISqlExecutor _sql;

        public SqlProductReferences(ISqlExecutor sql) => _sql = sql;

        public Task<string?> FindReferenceAsync(int productId, CancellationToken cancellationToken = default)
            => _sql.FindReferenceAsync("Production.Product", productId, cancellationToken);
    }
}
