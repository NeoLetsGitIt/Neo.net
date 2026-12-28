using System.Data.Common;
using System.Text;
using System.Text.RegularExpressions;
using MySqlConnector;
using Npgsql;

namespace Neo.Config.Tests;

/// <summary>
/// PostgreSQL · MySQL · MariaDB 의 임시 DB (neo_it_config_*). database/CommonDB.&lt;엔진&gt; 의 스크립트를 DbUp 실행기와 같은 순서로
/// 실행한다 (migrations/*.sql → programmable/*.sql, 이름 순서). Dispose 때 지운다.
/// 연결 문자열은 서버 수준(아무 DB) — 환경 변수 NEO_IT_POSTGRESQL / NEO_IT_MYSQL / NEO_IT_MARIADB (database/scripts/verify.ps1 -Test 가 넣는다).
/// </summary>
internal sealed partial class EngineTestDatabase : IAsyncDisposable
{
    public const string PostgreSqlVariable = "NEO_IT_POSTGRESQL";
    public const string MySqlVariable = "NEO_IT_MYSQL";
    public const string MariaDbVariable = "NEO_IT_MARIADB";

    private readonly string _server;
    private readonly string _name;
    private readonly bool _postgres;

    private EngineTestDatabase(string server, string name, bool postgres)
    {
        _server = server;
        _name = name;
        _postgres = postgres;
        ConnectionString = postgres
            ? new NpgsqlConnectionStringBuilder(server) { Database = name }.ConnectionString
            : new MySqlConnectionStringBuilder(server) { Database = name, AllowUserVariables = true }.ConnectionString;   // 프로시저 본문의 @변수 (DbUp 실행기와 같다)
    }

    public string ConnectionString { get; }

    /// <param name="project">database 아래 폴더 (CommonDB.PostgreSQL · CommonDB.MySql · CommonDB.MariaDB)</param>
    public static async Task<EngineTestDatabase> CreateAsync(string variable, string project)
    {
        var server = Environment.GetEnvironmentVariable(variable)!;
        var db = new EngineTestDatabase(server, $"neo_it_config_{Guid.NewGuid():N}"[..30], variable == PostgreSqlVariable);
        await db.ExecuteAsync(server, $"CREATE DATABASE {db._name}");

        var root = Path.Combine(FindRoot(), "database", project);
        foreach (var folder in new[] { "migrations", "programmable" })
        {
            foreach (var file in Directory.GetFiles(Path.Combine(root, folder), "*.sql").Order(StringComparer.Ordinal))
            {
                var text = await File.ReadAllTextAsync(file);
                foreach (var batch in db._postgres ? [text] : MySqlBatches(text))
                    await db.ExecuteAsync(db.ConnectionString, batch);
            }
        }
        return db;
    }

    public async ValueTask DisposeAsync()
    {
        if (_postgres)
        {
            NpgsqlConnection.ClearAllPools();
            await ExecuteAsync(_server, $"DROP DATABASE IF EXISTS {_name} WITH (FORCE)");
        }
        else
        {
            MySqlConnection.ClearAllPools();
            await ExecuteAsync(_server, $"DROP DATABASE IF EXISTS {_name}");
        }
    }

    private async Task ExecuteAsync(string cs, string sql)
    {
        await using DbConnection connection = _postgres ? new NpgsqlConnection(cs) : new MySqlConnection(cs);
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>mysql 클라이언트의 <c>DELIMITER</c> 지시어를 처리해 문장 묶음으로 나눈다 (DbUp 과 같은 규칙).</summary>
    private static IEnumerable<string> MySqlBatches(string text)
    {
        var delimiter = ";";
        var batch = new StringBuilder();
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (DelimiterLine().Match(line) is { Success: true } m)
            {
                if (HasStatement(batch)) yield return batch.ToString();
                batch.Clear();
                delimiter = m.Groups[1].Value;
                continue;
            }
            var trimmed = line.TrimEnd();
            if (delimiter != ";" && trimmed.EndsWith(delimiter, StringComparison.Ordinal))
            {
                batch.AppendLine(trimmed[..^delimiter.Length]);
                if (HasStatement(batch)) yield return batch.ToString();
                batch.Clear();
                continue;
            }
            batch.AppendLine(line);
        }
        if (HasStatement(batch)) yield return batch.ToString();
    }

    /// <summary>주석 · 빈 줄만 있으면 보내지 않는다 (MySQL 은 빈 쿼리를 오류로 본다).</summary>
    private static bool HasStatement(StringBuilder batch)
        => batch.ToString().Split('\n').Any(l => l.Trim() is { Length: > 0 } t && !t.StartsWith("--", StringComparison.Ordinal));

    [GeneratedRegex(@"^\s*DELIMITER\s+(\S+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex DelimiterLine();

    private static string FindRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Neo.net.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Neo.net.sln 을 찾을 수 없습니다.");
    }
}
