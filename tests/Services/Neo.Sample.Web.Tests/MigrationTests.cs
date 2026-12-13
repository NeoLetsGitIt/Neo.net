using Microsoft.EntityFrameworkCore;
using Neo.Data.EntityFramework;

namespace Neo.Sample.Web.Tests;

/// <summary>DB 없이 마이그레이션 누락(모델 ↔ 스냅샷 불일치)을 검사한다.</summary>
public class MigrationTests
{
    public static TheoryData<string> Providers => new() { "SqlServer", "MariaDb", "PostgreSql", "MySql" };

    private static DbContext Create(string provider) => provider switch
    {
        "SqlServer" => new Migrations.SqlServer.DesignTimeDbContextFactory().CreateDbContext(Array.Empty<string>()),
        "MariaDb" => new Migrations.MariaDb.DesignTimeDbContextFactory().CreateDbContext(Array.Empty<string>()),
        "PostgreSql" => new Migrations.PostgreSql.DesignTimeDbContextFactory().CreateDbContext(Array.Empty<string>()),
        "MySql" => new Migrations.MySql.DesignTimeDbContextFactory().CreateDbContext(Array.Empty<string>()),
        _ => throw new ArgumentOutOfRangeException(nameof(provider)),
    };

    [Theory]
    [MemberData(nameof(Providers))]
    public void Model_has_no_pending_changes(string provider)
    {
        using var context = Create(provider);

        Assert.NotEmpty(context.Database.GetMigrations());
        Assert.Empty(context.GetPendingModelChanges());
        Assert.Contains("Products", context.GenerateIdempotentScript());
    }
}
