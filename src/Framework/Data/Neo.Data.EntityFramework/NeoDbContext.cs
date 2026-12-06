using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Neo.Core.Domain;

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
        NeoModelConventions.Apply(modelBuilder, GetType().Assembly);
    }
}

/// <summary>Neo 공통 모델 규칙. 어떤 DbContext 에서든 OnModelCreating 에서 호출할 수 있다.</summary>
public static class NeoModelConventions
{
    /// <summary>
    /// - 지정 어셈블리의 IEntityTypeConfiguration 을 적용
    /// - ISoftDeletable 엔터티에 전역 필터(!IsDeleted) 적용
    /// </summary>
    public static void Apply(ModelBuilder modelBuilder, Assembly configurationAssembly)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(configurationAssembly);
        ApplySoftDeleteFilters(modelBuilder);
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
