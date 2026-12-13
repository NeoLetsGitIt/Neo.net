using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Neo.Core.Domain;
using Neo.Data;

namespace Neo.Data.EntityFramework;

/// <summary>
/// 서비스별 DbContext 의 기반 클래스. <see cref="NeoModelConventions"/> 를 적용한다.
/// 감사 필드/소프트 삭제/도메인 이벤트 발행은 인터셉터(AddNeoDbContext 가 등록)가 처리한다.
/// (ASP.NET Core Identity 를 함께 쓰는 서비스는 Neo.Identity 의 NeoIdentityDbContext 를 상속)
/// </summary>
public abstract class NeoDbContext : DbContext
{
    protected NeoDbContext(DbContextOptions options) : base(options)
    {
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);
        NeoModelConventions.Apply(modelBuilder, GetType().Assembly, this);
    }
}

/// <summary>Neo 공통 모델 규칙. 어떤 DbContext 에서든 OnModelCreating 에서 호출할 수 있다.</summary>
public static class NeoModelConventions
{
    [ThreadStatic] private static DbProvider? current;

    /// <summary>
    /// 지금 모델을 만드는 DbContext 의 엔진 — 구성(IEntityTypeConfiguration)에서 엔진별 SQL 을 고를 때 쓴다
    /// (생성 EF 구성의 손코드 훅 ConfigureCustom, docs/ENTITY_CODEGEN.md §11.5). <see cref="Apply"/> 가 구성을 적용하는 동안에만 쓸 수 있다.
    /// </summary>
    public static DbProvider CurrentProvider
        => current ?? throw new InvalidOperationException("CurrentProvider 는 NeoModelConventions.Apply(…, context) 가 구성을 적용하는 동안에만 쓸 수 있습니다.");

    /// <summary>
    /// - 지정 어셈블리의 IEntityTypeConfiguration 을 적용 (context 를 주면 그동안 <see cref="CurrentProvider"/> 로 엔진을 알려 준다)
    /// - ISoftDeletable 엔터티에 전역 필터(!IsDeleted) 적용
    /// </summary>
    public static void Apply(ModelBuilder modelBuilder, Assembly configurationAssembly, DbContext? context = null)
    {
        var previous = current;
        current = context is null ? null : ProviderOf(context);
        try
        {
            modelBuilder.ApplyConfigurationsFromAssembly(configurationAssembly);
        }
        finally
        {
            current = previous;
        }
        ApplySoftDeleteFilters(modelBuilder);
    }

    /// <summary>DbContext 의 EF 공급자 → Neo 엔진. 모르는 공급자(EF InMemory 등)는 null.</summary>
    public static DbProvider? ProviderOf(DbContext context) => context.Database.ProviderName switch
    {
        "Microsoft.EntityFrameworkCore.SqlServer" => DbProvider.SqlServer,
        "Npgsql.EntityFrameworkCore.PostgreSQL" => DbProvider.PostgreSql,
        "Pomelo.EntityFrameworkCore.MySql" => IsMariaDb(context) ? DbProvider.MariaDb : DbProvider.MySql,
        "Microsoft.EntityFrameworkCore.Sqlite" => DbProvider.SqliteMemory,
        _ => null,
    };

    // Pomelo 는 MySQL · MariaDB 가 같은 공급자다 — 옵션의 ServerVersion.Type 으로 가른다 (Pomelo 를 참조하지 않으려고 리플렉션)
    private static bool IsMariaDb(DbContext context)
    {
        var extension = context.GetService<IDbContextOptions>().Extensions.FirstOrDefault(e => e.GetType().Name == "MySqlOptionsExtension");
        var version = extension?.GetType().GetProperty("ServerVersion")?.GetValue(extension);
        return string.Equals(version?.GetType().GetProperty("Type")?.GetValue(version)?.ToString(), "MariaDb", StringComparison.Ordinal);
    }

    private static void ApplySoftDeleteFilters(ModelBuilder modelBuilder)
    {
        foreach (IMutableEntityType entityType in modelBuilder.Model.GetEntityTypes())
        {
            if (entityType.BaseType is not null || entityType.IsOwned()) continue;
            if (!typeof(ISoftDeletable).IsAssignableFrom(entityType.ClrType)) continue;
            if (entityType.GetQueryFilter() is not null) continue; // 직접 정의한 필터 우선

            var parameter = Expression.Parameter(entityType.ClrType, "e");
            var body = Expression.Not(Expression.Property(parameter, nameof(ISoftDeletable.IsDeleted)));
            entityType.SetQueryFilter(Expression.Lambda(body, parameter));
        }
    }
}
