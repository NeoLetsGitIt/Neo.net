namespace Neo.Heroes.Infrastructure;

/// <summary>
/// 공급자별 마이그레이션 어셈블리 이름. EF Core 는 한 어셈블리에 같은 DbContext 의 마이그레이션을
/// 공급자별로 두 벌 둘 수 없으므로 프로젝트를 나눈다. (웹 프로젝트가 두 어셈블리를 모두 참조해 배포한다)
/// </summary>
public static class MigrationAssemblies
{
    public const string SqlServer = "Neo.Heroes.Migrations.SqlServer";
    public const string MariaDb = "Neo.Heroes.Migrations.MariaDb";
    public const string PostgreSql = "Neo.Heroes.Migrations.PostgreSql";
    public const string MySql = "Neo.Heroes.Migrations.MySql";
}
