using Microsoft.EntityFrameworkCore;
using Neo.Data.EntityFramework;

namespace Neo.Heroes.Tests;

/// <summary>
/// DB 없이 마이그레이션을 점검한다. 엔터티/매핑을 바꾸고 마이그레이션을 추가하지 않으면 실패한다.
/// 해결: dotnet ef migrations add &lt;이름&gt; --project src/Services/Heroes/Neo.Heroes.Migrations.{SqlServer|MariaDb|PostgreSql|MySql}
/// </summary>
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
        var pending = context.GetPendingModelChanges();
        Assert.True(pending.Count == 0, $"{provider}: 마이그레이션되지 않은 모델 변경 {pending.Count}건 — dotnet ef migrations add 가 필요합니다.");
    }

    [Theory]
    [MemberData(nameof(Providers))]
    public void Idempotent_script_creates_service_and_identity_tables(string provider)
    {
        using var context = Create(provider);
        var script = context.GenerateIdempotentScript();

        Assert.Contains("Heroes", script);
        Assert.Contains("Comics", script);
        Assert.Contains("AspNetUsers", script);
        Assert.Contains("__EFMigrationsHistory", script);
    }
}
