// CommonDB PostgreSQL 배포 (Atlas + DbUp 혼합 방식)
//   1단계 migrations/*.sql   : 아직 실행하지 않은 것만 이름 순서로 실행, public.schema_versions 에 기록
//                              (Atlas 가 schema/ 와 비교해 만든 테이블 변경 스크립트. atlas.sum 은 .sql 이 아니라 제외됨)
//   2단계 programmable/*.sql : 매번 전부 다시 실행 (CREATE OR REPLACE FUNCTION), 기록하지 않음, 한 트랜잭션
//
// 사용:  dotnet run -- "<연결 문자열>" [--list]
//        연결 문자열을 생략하면 환경 변수 COMMONDB_PG 를 쓴다.
//        --list : 실행할 스크립트만 보여 주고 아무것도 바꾸지 않는다.
//
// 주의: DbUp 의 $변수$ 치환은 끈다 (PL/pgSQL 의 $tag$ 달러 인용과 충돌하므로).
using DbUp;
using DbUp.Builder;
using DbUp.Engine;
using DbUp.Helpers;
using DbUp.ScriptProviders;

var listOnly = args.Contains("--list", StringComparer.OrdinalIgnoreCase);
var connectionString = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
                       ?? Environment.GetEnvironmentVariable("COMMONDB_PG");

if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("연결 문자열이 필요합니다 (인자 또는 환경 변수 COMMONDB_PG).");
    Console.Error.WriteLine("  예) Host=localhost;Port=5432;Database=commondb;Username=postgres;Password=...");
    return 2;
}

string cs = connectionString;
var root = AppContext.BaseDirectory;
var sqlOnly = new FileSystemScriptOptions
{
    Filter = path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase),
    IncludeSubDirectories = false,
};

UpgradeEngine Build(string folder, Func<UpgradeEngineBuilder, UpgradeEngineBuilder> configure) =>
    configure(DeployChanges.To.PostgresqlDatabase(cs)
            .WithScriptsFromFileSystem(Path.Combine(root, folder), sqlOnly)
            .WithVariablesDisabled()
            .LogToConsole())
        .Build();

var migrations = Build("migrations", b => b
    .JournalToPostgresqlTable("public", "schema_versions")
    .WithTransactionPerScript());

var programmable = Build("programmable", b => b
    .JournalTo(new NullJournal())
    .WithTransaction());

if (listOnly)
{
    Print("migrations (미실행)", migrations.GetScriptsToExecute());
    Print("programmable (항상 실행)", programmable.GetScriptsToExecute());
    return 0;
}

EnsureDatabase.For.PostgresqlDatabase(cs);

foreach (var (name, engine) in new[] { ("migrations", migrations), ("programmable", programmable) })
{
    var result = engine.PerformUpgrade();
    if (!result.Successful)
    {
        Console.ForegroundColor = ConsoleColor.Red;
        Console.Error.WriteLine($"[{name}] 실패: {result.ErrorScript?.Name}");
        Console.Error.WriteLine(result.Error);
        Console.ResetColor();
        return 1;
    }
    Console.WriteLine($"[{name}] {result.Scripts.Count()} 개 실행");
}

Console.ForegroundColor = ConsoleColor.Green;
Console.WriteLine("완료");
Console.ResetColor();
return 0;

static void Print(string title, IEnumerable<SqlScript> scripts)
{
    Console.WriteLine($"== {title}");
    foreach (var s in scripts)
        Console.WriteLine($"  {s.Name}");
}
