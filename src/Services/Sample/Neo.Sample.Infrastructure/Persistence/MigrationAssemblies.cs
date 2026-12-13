namespace Neo.Sample.Infrastructure;

/// <summary>공급자별 마이그레이션 어셈블리 이름 (Heroes 의 MigrationAssemblies 설명 참고).</summary>
public static class MigrationAssemblies
{
    public const string SqlServer = "Neo.Sample.Migrations.SqlServer";
    public const string MariaDb = "Neo.Sample.Migrations.MariaDb";
    public const string PostgreSql = "Neo.Sample.Migrations.PostgreSql";
    public const string MySql = "Neo.Sample.Migrations.MySql";
}
