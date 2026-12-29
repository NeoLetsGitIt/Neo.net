using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Neo.Dba.Web.Dba;

/// <summary>appsettings 의 "Neo:Dba" 섹션.</summary>
public sealed class DbaOptions
{
    public const string SectionName = "Neo:Dba";

    public List<DbaServer> Servers { get; set; } = [];

    /// <summary>결과셋 하나에서 화면에 보여 줄 최대 행 수.</summary>
    public int MaxRows { get; set; } = 500;

    /// <summary>진단 · 계획 조회의 시간 제한(초). 승인한 유지보수 실행에는 제한이 없다.</summary>
    public int QueryTimeoutSeconds { get; set; } = 600;
}

/// <summary>CommonDB 가 배포된 DB 서버 한 대.</summary>
public sealed class DbaServer
{
    public string Name { get; set; } = "";

    /// <summary>DB 종류. 생략하면 SQL Server.</summary>
    public DbaEngine Engine { get; set; }

    /// <summary>CommonDB 로 연결하는 문자열.</summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>true 면 유지보수 작업을 승인한 뒤 실행할 수 있다. 기본은 계획만.</summary>
    public bool AllowExecute { get; set; }

    /// <summary>DBA 화면이 켜져 있는 동안 상태를 점검할 간격(분). 0 = 하지 않음. 생략하면 SQL Server 는 0 (Agent 작업이 한다), 나머지는 30.</summary>
    public int? CollectMinutes { get; set; }
}

/// <param name="Title">결과셋 바로 앞의 PRINT 문구 또는 구역 제목 (없으면 null).</param>
public sealed record ResultTable(string? Title, IReadOnlyList<string> Columns, IReadOnlyList<string?[]> Rows, bool Truncated)
{
    public int IndexOf(string column)
    {
        for (var i = 0; i < Columns.Count; i++)
            if (string.Equals(Columns[i], column, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}

/// <param name="Error">서버가 돌려준 오류. 있어도 그 전까지 받은 결과는 Tables 에 남는다.</param>
public sealed record ExecutionResult(IReadOnlyList<ResultTable> Tables, IReadOnlyList<string> Messages, string? Error, TimeSpan Elapsed);

/// <summary>설정된 서버 목록과, 그 서버에서 명령을 실행해 화면용 문자열로 바꾸는 일.</summary>
public sealed class DbaServers(IOptionsMonitor<DbaOptions> options)
{
    public IReadOnlyList<DbaServer> All => options.CurrentValue.Servers;

    public DbaServer? Find(string? name) => All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>등록한 서버가 아니라 DB 종류만 고른 것. Query 와 Background 만 볼 수 있다.</summary>
    public static IReadOnlyList<DbaServer> Offline { get; } = [.. Enum.GetValues<DbaEngine>().Select(e => new DbaServer { Name = "~" + e, Engine = e })];

    public static bool IsOffline(DbaServer server) => Offline.Contains(server);

    /// <summary>화면에서 고른 서버 또는 DB 종류. 없으면 첫 서버, 서버도 없으면 SQL Server.</summary>
    public DbaServer Choose(string? name) => Find(name) ?? Offline.FirstOrDefault(s => s.Name == name) ?? All.FirstOrDefault() ?? Offline[0];

    /// <summary>SQL 문장을 실행한다.</summary>
    /// <param name="timeoutSeconds">null 이면 설정값, 0 이면 제한 없음.</param>
    public Task<ExecutionResult> ExecuteAsync(
        DbaServer server, string sql, IEnumerable<KeyValuePair<string, string>>? parameters = null, int? timeoutSeconds = null, CancellationToken cancellationToken = default)
        => RunAsync(server, (dialect, command) =>
        {
            command.CommandText = sql;
            foreach (var (name, value) in parameters ?? []) dialect.AddText(command, name, value);
        }, timeoutSeconds, null, cancellationToken);

    /// <summary>프로시저를 부른다. 이름과 인자는 <see cref="ProcedureCatalog"/> 가 서버에서 읽은 것이다.</summary>
    /// <param name="onMessage">PRINT · RAISERROR … WITH NOWAIT · RAISE NOTICE 메시지가 올 때마다 불린다.</param>
    public Task<ExecutionResult> CallAsync(
        DbaServer server, ProcedureInfo procedure, IReadOnlyCollection<KeyValuePair<string, string>> values,
        int? timeoutSeconds = null, Action<string>? onMessage = null, CancellationToken cancellationToken = default)
        => RunAsync(server, (dialect, command) => dialect.PrepareCall(command, procedure, values), timeoutSeconds, onMessage, cancellationToken);

    private async Task<ExecutionResult> RunAsync(
        DbaServer server, Action<DbaDialect, DbCommand> prepare, int? timeoutSeconds, Action<string>? onMessage, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        var tables = new List<ResultTable>();
        var messages = new List<string>();
        string? title = null;
        var titled = false;   // title 이 제목 결과셋에서 온 것
        string? error = null;
        // 제목 결과셋 다음에 와야 할 내용이 없으면 빈 표로 남긴다
        void CloseTitle()
        {
            if (title is not null && titled) tables.Add(new ResultTable(title, [], [], false));
            (title, titled) = (null, false);
        }

        try
        {
            var dialect = DbaDialect.Of(server);
            await using var connection = dialect.Connect(server.ConnectionString, (message, isTitle) =>
            {
                messages.Add(message);
                if (isTitle) title = message;
                onMessage?.Invoke(message);
            });
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var command = connection.CreateCommand();
            prepare(dialect, command);
            command.CommandTimeout = timeoutSeconds ?? options.CurrentValue.QueryTimeoutSeconds;

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            do
            {
                if (reader.FieldCount == 0) continue;
                if (IsTitle(reader))
                {
                    CloseTitle();
                    if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        var note = reader.FieldCount == 3 && !reader.IsDBNull(2) ? $" ({reader.GetString(2)})" : "";
                        (title, titled) = ($"[{reader.GetString(0)}] {reader.GetString(1)}{note}", true);
                    }

                    continue;
                }

                var heading = title;
                (title, titled) = (null, false);
                if (IsSectioned(reader)) await ReadSectionsAsync(reader, tables, cancellationToken).ConfigureAwait(false);
                else tables.Add(await ReadAsync(reader, heading, cancellationToken).ConfigureAwait(false));
            }
            while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));
            CloseTitle();
        }
        catch (DbException e) when (!cancellationToken.IsCancellationRequested)
        {
            error = e.Message;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or TimeoutException)   // 연결 문자열이 잘못됨 등
        {
            error = e.Message;
        }

        return new ExecutionResult(tables, messages, error, watch.Elapsed);
    }

    // PostgreSQL 의 usp_perf_* 는 모양이 다른 결과를 (section, title, row_no, data json) 하나로 모아 준다 (402_ufn_perf_run.sql)
    private static bool IsSectioned(DbDataReader reader)
        => reader.FieldCount == 4 && reader.GetName(0) == "section" && reader.GetName(1) == "title" && reader.GetName(2) == "row_no" && reader.GetName(3) == "data";

    // MySQL 의 usp_perf_* 는 구역마다 제목 한 행(section, title, 있으면 note)을 먼저, 내용을 다음 결과셋으로 준다
    private static bool IsTitle(DbDataReader reader)
        => reader.FieldCount is 2 or 3 && reader.GetName(0) == "section" && reader.GetName(1) == "title" && (reader.FieldCount == 2 || reader.GetName(2) == "note");

    /// <summary>구역마다 표 하나로 되돌린다. 열은 그 구역 첫 행의 JSON 키다.</summary>
    private async Task ReadSectionsAsync(DbDataReader reader, List<ResultTable> tables, CancellationToken cancellationToken)
    {
        string? current = null;
        string[] columns = [];
        List<string?[]> rows = [];
        var truncated = false;
        void Close()
        {
            if (current is not null) tables.Add(new ResultTable(current, columns, rows, truncated));
        }

        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var heading = $"[{reader.GetString(0)}] {reader.GetString(1)}";
            if (heading != current)
            {
                Close();
                (current, columns, rows, truncated) = (heading, [], [], false);
            }

            if (reader.IsDBNull(3)) continue;   // 결과가 없는 구역
            if (rows.Count == options.CurrentValue.MaxRows)
            {
                truncated = true;
                continue;
            }

            using var json = JsonDocument.Parse(reader.GetString(3));
            var values = json.RootElement.EnumerateObject().ToList();
            if (rows.Count == 0) columns = [.. values.Select(p => p.Name)];
            rows.Add([.. values.Select(p => p.Value.ValueKind switch
            {
                JsonValueKind.Null => null,
                JsonValueKind.String => p.Value.GetString(),
                _ => p.Value.GetRawText(),
            })]);
        }

        Close();
    }

    private async Task<ResultTable> ReadAsync(DbDataReader reader, string? title, CancellationToken cancellationToken)
    {
        var columns = Enumerable.Range(0, reader.FieldCount).Select(reader.GetName).ToArray();
        var rows = new List<string?[]>();
        var truncated = false;
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            // 남은 행도 끝까지 읽어야 다음 결과셋과 오류를 받을 수 있다
            if (rows.Count == options.CurrentValue.MaxRows)
            {
                truncated = true;
                continue;
            }

            var row = new string?[columns.Length];
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) || reader.GetValue(i) is DateTime { Ticks: 0 } ? null : Format(reader.GetValue(i));
            rows.Add(row);
        }

        return new ResultTable(title, columns, rows, truncated);
    }

    private static string Format(object value) => value switch
    {
        DateTime time => time.ToString(time.Millisecond == 0 ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
        bool flag => flag ? "1" : "0",
        byte[] bytes => "0x" + Convert.ToHexString(bytes),
        IFormattable number => number.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}
