using System.Globalization;

namespace Neo.Dba.Web.Dba;

public sealed record HealthRow(string Code, string Target, int Severity, string Verdict);

public sealed record MaintenanceRow(string Time, string Procedure, string Database, string Action, string Status, string? Error);

/// <param name="Error">서버에 연결하지 못했거나 CommonDB 가 없을 때.</param>
/// <param name="MinutesAgo">마지막 점검이 몇 분 전인지. null = 점검한 적 없음.</param>
public sealed record ServerHealth(string Server, string? Error, string? CheckTime, int? MinutesAgo, IReadOnlyList<HealthRow> Rows, IReadOnlyList<MaintenanceRow> Maintenance)
{
    /// <summary>상태 점검은 30분마다 돈다. 2시간 넘게 기록이 없으면 멈춘 것으로 본다 (uspMonNotify 의 기준과 같다).</summary>
    public bool IsStale => MinutesAgo is null or > 120;

    public int Critical => Rows.Count(r => r.Severity == 2);

    public int Warning => Rows.Count(r => r.Severity == 1);

    public IEnumerable<HealthRow> Problems => Rows.Where(r => r.Severity > 0);

    public IEnumerable<HealthRow> Of(params string[] codes) => Rows.Where(r => codes.Contains(r.Code));
}

/// <summary>uspMonCollectHealth 가 저장한 마지막 점검과 유지보수 기록을 읽는다.</summary>
public sealed class HealthReader(DbaServers servers)
{
    public async Task<ServerHealth> ReadAsync(DbaServer server, CancellationToken cancellationToken = default)
    {
        var result = await servers.ExecuteAsync(server, DbaDialect.Of(server).HealthQuery, timeoutSeconds: 30, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.Error is not null) return new ServerHealth(server.Name, result.Error, null, null, [], []);

        var last = result.Tables[0].Rows[0];
        return new ServerHealth(server.Name, null, last[0], last[1] is { } minutes ? int.Parse(minutes, CultureInfo.InvariantCulture) : null,
            [.. result.Tables[1].Rows.Select(r => new HealthRow(r[0]!, r[1]!, int.Parse(r[2]!, CultureInfo.InvariantCulture), r[3]!))],
            [.. result.Tables[2].Rows.Select(r => new MaintenanceRow(r[0]!, r[1]!, r[2]!, r[3]!, r[4]!, r[5]))]);
    }

    /// <summary>지금 점검한다 (기록을 쓸 권한 필요. SQL Server 는 DbaOperator). 오류가 있으면 돌려준다.</summary>
    public async Task<string?> CollectAsync(DbaServer server, CancellationToken cancellationToken = default)
        => (await servers.ExecuteAsync(server, DbaDialect.Of(server).CollectCommand, timeoutSeconds: 120, cancellationToken: cancellationToken).ConfigureAwait(false)).Error;
}
