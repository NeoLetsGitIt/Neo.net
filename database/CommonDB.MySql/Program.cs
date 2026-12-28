// CommonDB MySQL 배포 (Atlas + DbUp 혼합 방식)
//   1단계 migrations/*.sql   : 아직 실행하지 않은 것만 이름 순서로 실행, schemaversions 테이블에 기록
//   2단계 programmable/*.sql : 매번 전부 다시 실행 (DROP + CREATE PROCEDURE/FUNCTION), 기록하지 않음
//
// 사용:  dotnet run -- "<연결 문자열>" [--list]
//        연결 문자열을 생략하면 환경 변수 COMMONDB_MYSQL 을 쓴다.
//        예) Server=localhost;Port=3306;Database=commondb;Uid=root;Pwd=...;AllowPublicKeyRetrieval=true;SslMode=None
//
// MySQL 은 DDL 이 자동 커밋되므로 트랜잭션을 쓰지 않는다 (함수 교체 중 잠깐 객체가 없는 순간이 있다).
// 스크립트의 DELIMITER // ... // 는 DbUp 이 나눠서 실행한다. $변수$ 치환은 끈다.
using DbUp;
using DbUp.Builder;
using DbUp.Engine;
using DbUp.Helpers;
using DbUp.ScriptProviders;
using MySqlConnector;

var listOnly = args.Contains("--list", StringComparer.OrdinalIgnoreCase);
var connectionString = args.FirstOrDefault(a => !a.StartsWith("--", StringComparison.Ordinal))
                       ?? Environment.GetEnvironmentVariable("COMMONDB_MYSQL");

if (string.IsNullOrWhiteSpace(connectionString))
{
    Console.Error.WriteLine("연결 문자열이 필요합니다 (인자 또는 환경 변수 COMMONDB_MYSQL).");
    return 2;
}

// 프로시저 본문이 사용자 변수(@neo_…)를 쓴다. 이 설정이 없으면 드라이버가 매개 변수로 보고 거부한다.
string cs = new MySqlConnectionStringBuilder(connectionString) { AllowUserVariables = true }.ConnectionString;
var root = AppContext.BaseDirectory;
var sqlOnly = new FileSystemScriptOptions
{
    Filter = path => path.EndsWith(".sql", StringComparison.OrdinalIgnoreCase),
    IncludeSubDirectories = false,
};

UpgradeEngine Build(string folder, Func<UpgradeEngineBuilder, UpgradeEngineBuilder> configure) =>
    configure(DeployChanges.To.MySqlDatabase(cs)
            .WithScriptsFromFileSystem(Path.Combine(root, folder), sqlOnly)
            .WithVariablesDisabled()
            .WithoutTransaction()
            .LogToConsole())
        .Build();

var migrations = Build("migrations", b => b);
var programmable = Build("programmable", b => b.JournalTo(new NullJournal()));

if (listOnly)
{
    Print("migrations (미실행)", migrations.GetScriptsToExecute());
    Print("programmable (항상 실행)", programmable.GetScriptsToExecute());
    return 0;
}

EnsureDatabase.For.MySqlDatabase(cs);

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
