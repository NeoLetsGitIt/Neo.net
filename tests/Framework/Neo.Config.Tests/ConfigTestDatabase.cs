using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;

namespace Neo.Config.Tests;

/// <summary>환경 변수가 설정된 경우에만 실행 (실제 DB 통합 테스트).</summary>
public sealed class IntegrationFactAttribute : FactAttribute
{
    public IntegrationFactAttribute(string environmentVariable)
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(environmentVariable)))
            Skip = $"{environmentVariable} 미설정 — 실제 서버 통합 테스트를 건너뜁니다.";
    }
}

/// <summary>
/// 실제 SQL Server 의 임시 DB (neo_it_config_*). database/CommonDB.SQLServer 의 스크립트를 실행하고, Dispose 때 지운다.
/// 연결 문자열은 NEO_IT_SQLSERVER 환경 변수 (master 등 아무 DB).
/// </summary>
internal sealed partial class ConfigTestDatabase : IAsyncDisposable
{
    public const string Variable = "NEO_IT_SQLSERVER";

    /// <summary>
    /// SQL Server 를 쓰는 테스트 클래스는 나란히 돌리지 않는다. 진단 SP 는 서버의 모든 DB 를 보므로,
    /// 다른 클래스가 임시 DB 를 지우는 순간과 겹치면 "Database … is in transition" 으로 실패한다.
    /// </summary>
    public const string Collection = "SQL Server";

    private readonly string _master;
    private readonly string _name;

    private ConfigTestDatabase(string master, string name)
    {
        _master = master;
        _name = name;
        ConnectionString = new SqlConnectionStringBuilder(master) { InitialCatalog = name }.ConnectionString;
    }

    public string ConnectionString { get; }

    /// <summary>임시 DB 를 만들고 생성 SP 의 CATCH 가 부르는 오류 로그 SP 대역을 넣는다.</summary>
    public static async Task<ConfigTestDatabase> CreateAsync()
    {
        var master = Environment.GetEnvironmentVariable(Variable)!;
        var db = new ConfigTestDatabase(master, $"neo_it_config_{Guid.NewGuid():N}"[..30]);
        await ExecuteAsync(master, $"CREATE DATABASE [{db._name}]");
        await db.ExecuteAsync("""
            CREATE PROCEDURE dbo.uspLogErrorHandle
                @ERROR_NUMBER INT, @ERROR_SEVERITY INT, @ERROR_STATE INT, @ERROR_PROCEDURE NVARCHAR(128),
                @ERROR_LINE INT, @ERROR_MESSAGE NVARCHAR(2048), @CALLER NVARCHAR(MAX), @ErrorLogID INT = 0 OUTPUT
            AS RETURN 0;
            """);
        return db;
    }

    /// <summary>
    /// 빈 임시 DB. <paramref name="project"/> 가 true 면 CommonDB.SQLServer.sqlproj 의 객체를 전부 만든다 (SSDT 게시 대신 종류 순서대로 실행).
    /// </summary>
    public static async Task<ConfigTestDatabase> CreateCommonAsync(bool project)
    {
        var master = Environment.GetEnvironmentVariable(Variable)!;
        var db = new ConfigTestDatabase(master, $"neo_it_common_{Guid.NewGuid():N}"[..30]);
        var folder = Path.Combine(FindRoot(), "database", "CommonDB.SQLServer");
        var sqlproj = XDocument.Load(Path.Combine(folder, "CommonDB.SQLServer.sqlproj"));
        var ns = sqlproj.Root!.Name.Namespace;
        await ExecuteAsync(master, $"CREATE DATABASE [{db._name}] COLLATE {sqlproj.Descendants(ns + "DefaultCollation").First().Value}");
        if (!project) return db;

        var files = sqlproj.Descendants(ns + "Build").Select(b => b.Attribute("Include")?.Value).OfType<string>()
            .Select(p => Path.Combine(folder, p.Replace('\\', Path.DirectorySeparatorChar))).ToList();
        foreach (var file in files.Where(p => p.EndsWith(".xsd", StringComparison.OrdinalIgnoreCase)))
        {
            var xsd = (await File.ReadAllTextAsync(file)).Replace("'", "''");
            await db.ExecuteAsync($"CREATE XML SCHEMA COLLECTION dbo.[{Path.GetFileNameWithoutExtension(file)}] AS N'{xsd}'");
        }

        var batches = new List<(int Order, string Sql)>();
        foreach (var file in files.Where(p => p.EndsWith(".sql", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var batch in SplitBatches(await File.ReadAllTextAsync(file)).Where(b => !string.IsNullOrWhiteSpace(b)))
                batches.Add((Order(batch), batch));
        }
        foreach (var (_, sql) in batches.OrderBy(b => b.Order)) await db.ExecuteAsync(sql);
        return db;

        // 타입 → 테이블 → 인덱스 · 제약 · 역할 → 함수 → 프로시저 → 트리거 → 설명(확장 속성) · 권한
        static int Order(string batch) => CreateKind().Match(batch).Groups[1].Value.ToUpperInvariant() switch
        {
            "TYPE" => 0, "TABLE" => 1, "FUNCTION" => 3, "PROCEDURE" => 4, "TRIGGER" => 5,
            _ when batch.Contains("sp_addextendedproperty", StringComparison.OrdinalIgnoreCase) => 6,
            _ when batch.TrimStart().StartsWith("GRANT ", StringComparison.OrdinalIgnoreCase) || batch.TrimStart().StartsWith("ALTER ROLE ", StringComparison.OrdinalIgnoreCase) => 6,
            _ => 2,
        };
    }

    public string Name => _name;

    /// <summary>database/CommonDB.SQLServer/Config 아래 스크립트들을 순서대로 실행한다 (GO 로 나눈다).</summary>
    /// <param name="relativePaths">Config 폴더 기준 (예: "Generated/ConfigServer.g.sql", "uspConfigGetValue.sql")</param>
    public async Task DeployAsync(params string[] relativePaths)
    {
        var folder = Path.Combine(FindRoot(), "database", "CommonDB.SQLServer", "Config");
        foreach (var relative in relativePaths)
        {
            var text = await File.ReadAllTextAsync(Path.Combine(folder, relative));
            foreach (var batch in GoSeparator().Split(text).Where(b => !string.IsNullOrWhiteSpace(b)))
                await ExecuteAsync(batch);
        }
    }

    public Task ExecuteAsync(string sql) => ExecuteAsync(ConnectionString, sql);

    public async ValueTask DisposeAsync()
    {
        SqlConnection.ClearAllPools();
        await ExecuteAsync(_master, $"ALTER DATABASE [{_name}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{_name}]");
    }

    private static async Task ExecuteAsync(string cs, string sql)
    {
        await using var connection = new SqlConnection(cs);
        await connection.OpenAsync();
        await using var command = new SqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Neo.net.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Neo.net.sln 을 찾을 수 없습니다.");
    }

    /// <summary>GO 로 나눈다. 문자열 · 주석 안의 GO (스크립트를 만드는 SP, 파일 끝의 TEST CODE) 는 구분자가 아니다.</summary>
    private static List<string> SplitBatches(string text)
    {
        var batches = new List<string>();
        var start = 0;
        foreach (Match token in BatchToken().Matches(text))
        {
            if (!token.Groups["go"].Success) continue;
            batches.Add(text[start..token.Index]);
            start = token.Index + token.Length;
        }
        batches.Add(text[start..]);
        return batches;
    }

    [GeneratedRegex(@"'(?:[^']|'')*'|--[^\n]*|/\*[\s\S]*?\*/|(?<go>^[ \t]*GO[ \t]*\r?$)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex BatchToken();

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();

    [GeneratedRegex(@"^\s*CREATE\s+(TYPE|TABLE|FUNCTION|PROCEDURE|TRIGGER)\b", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex CreateKind();
}
