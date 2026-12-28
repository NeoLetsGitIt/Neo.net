using System.Data;
using System.Diagnostics;
using System.Globalization;
using Microsoft.Data.SqlClient;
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

/// <summary>CommonDB 가 배포된 SQL Server 한 대.</summary>
public sealed class DbaServer
{
    public string Name { get; set; } = "";

    /// <summary>CommonDB 로 연결하는 문자열.</summary>
    public string ConnectionString { get; set; } = "";

    /// <summary>true 면 유지보수 작업을 승인한 뒤 실행할 수 있다. 기본은 계획만.</summary>
    public bool AllowExecute { get; set; }
}

/// <param name="Title">결과셋 바로 앞의 PRINT 문구 (없으면 null).</param>
public sealed record ResultTable(string? Title, IReadOnlyList<string> Columns, IReadOnlyList<string?[]> Rows, bool Truncated)
{
    public int IndexOf(string column)
    {
        for (var i = 0; i < Columns.Count; i++)
            if (string.Equals(Columns[i], column, StringComparison.OrdinalIgnoreCase)) return i;
        return -1;
    }
}

/// <param name="Error">SQL Server 가 돌려준 오류. 있어도 그 전까지 받은 결과는 Tables 에 남는다.</param>
public sealed record ExecutionResult(IReadOnlyList<ResultTable> Tables, IReadOnlyList<string> Messages, string? Error, TimeSpan Elapsed);

/// <summary>설정된 서버 목록과, 그 서버에서 명령을 실행해 화면용 문자열로 바꾸는 일.</summary>
public sealed class DbaServers(IOptionsMonitor<DbaOptions> options)
{
    public IReadOnlyList<DbaServer> All => options.CurrentValue.Servers;

    public DbaServer? Find(string? name) => All.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <param name="timeoutSeconds">null 이면 설정값, 0 이면 제한 없음.</param>
    /// <param name="onMessage">PRINT · RAISERROR … WITH NOWAIT 메시지가 올 때마다 불린다.</param>
    public async Task<ExecutionResult> ExecuteAsync(
        DbaServer server, string sql, CommandType type = CommandType.Text, IEnumerable<KeyValuePair<string, string>>? parameters = null,
        int? timeoutSeconds = null, Action<string>? onMessage = null, CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var tables = new List<ResultTable>();
        var messages = new List<string>();
        string? title = null;
        string? error = null;
        try
        {
            await using var connection = new SqlConnection(server.ConnectionString);
            connection.InfoMessage += (_, e) =>
            {
                foreach (SqlError line in e.Errors)
                {
                    if (line.Number is 5701 or 5703 or 8153) continue;   // DB · 언어 변경 알림, 집계의 NULL 경고
                    messages.Add(line.Message);
                    title = line.Message;
                    onMessage?.Invoke(line.Message);
                }
            };
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);

            await using var command = connection.CreateCommand();
            command.CommandText = sql;
            command.CommandType = type;
            command.CommandTimeout = timeoutSeconds ?? options.CurrentValue.QueryTimeoutSeconds;
            // 값은 문자열로 넘기고 형 변환은 서버에 맡긴다 (bit '1', int '30', datetime2 '2026-01-02 03:04')
            foreach (var (name, value) in parameters ?? []) command.Parameters.Add(name, SqlDbType.NVarChar, -1).Value = value;

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            do
            {
                if (reader.FieldCount == 0) continue;
                var heading = title;
                title = null;
                tables.Add(await ReadAsync(reader, heading, cancellationToken).ConfigureAwait(false));
            }
            while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));
        }
        catch (SqlException e) when (!cancellationToken.IsCancellationRequested)
        {
            error = e.Message;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException)   // 연결 문자열이 잘못됨 등
        {
            error = e.Message;
        }

        return new ExecutionResult(tables, messages, error, watch.Elapsed);
    }

    private async Task<ResultTable> ReadAsync(SqlDataReader reader, string? title, CancellationToken cancellationToken)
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
            for (var i = 0; i < row.Length; i++) row[i] = reader.IsDBNull(i) ? null : Format(reader.GetValue(i));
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
