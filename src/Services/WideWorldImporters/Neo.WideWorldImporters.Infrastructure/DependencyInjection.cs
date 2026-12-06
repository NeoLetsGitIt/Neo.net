using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Neo.Data;
using Neo.Data.Sql;
using Neo.Data.SqlServer;
using Neo.Infrastructure;
using Neo.Samples.Common;
using Neo.WideWorldImporters.Application;
using Neo.WideWorldImporters.Infrastructure.Persistence;

namespace Neo.WideWorldImporters.Infrastructure;

public static class DependencyInjection
{
    /// <summary>
    /// 업무 DB: 이미 있는 WideWorldImporters (Neo:Database:ConnectionString). 스키마는 만들거나 바꾸지 않는다 — 마이그레이션 없음.
    /// 회원 DB: Neo:IdentityDatabase (기본 NeoSamplesIdentity, AdventureWorks 샘플과 공유).
    /// </summary>
    public static IServiceCollection AddWideWorldImportersInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        var db = configuration.GetSection(DatabaseOptions.SectionName).Get<DatabaseOptions>() ?? new DatabaseOptions();
        if (string.IsNullOrWhiteSpace(db.ConnectionString))
            throw new InvalidOperationException($"{DatabaseOptions.SectionName}:ConnectionString 에 WideWorldImporters 연결 문자열이 필요합니다.");

        services.AddSingleton(configuration.GetSection(WideWorldImportersOptions.SectionName).Get<WideWorldImportersOptions>() ?? new WideWorldImportersOptions());
        services.AddNeoSqlServer<WideWorldImportersDbContext>(db.ConnectionString);
        services.AddSampleIdentity(configuration);
        services.AddNeoInfrastructure(handlerAssemblies: typeof(Application.DependencyInjection).Assembly);
        services.AddScoped<IStockItemReferences, SqlStockItemReferences>();
        return services;
    }

    public static Task InitializeWideWorldImportersAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
        => services.InitializeSampleIdentityAsync(cancellationToken);

    private sealed class SqlStockItemReferences : IStockItemReferences
    {
        private readonly ISqlExecutor _sql;

        public SqlStockItemReferences(ISqlExecutor sql) => _sql = sql;

        public Task<string?> FindReferenceAsync(int stockItemId, CancellationToken cancellationToken = default)
            => _sql.FindReferenceAsync("Warehouse.StockItems", stockItemId, cancellationToken);
    }
}
