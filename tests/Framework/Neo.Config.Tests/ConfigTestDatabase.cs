using System.Text.RegularExpressions;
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

    [GeneratedRegex(@"^\s*GO\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GoSeparator();
}
