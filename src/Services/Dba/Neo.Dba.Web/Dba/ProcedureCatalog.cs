using System.Text.RegularExpressions;

namespace Neo.Dba.Web.Dba;

public enum ProcedureKind { Diagnostic, Maintenance }

/// <param name="Required">기본값이 없는 인자.</param>
/// <param name="Default">프로시저에 적힌 기본값 그대로 (예: NULL, 'FULL', 1).</param>
/// <param name="Help">인자 옆 주석.</param>
public sealed record ProcedureParameter(string Name, string Type, bool Required, string? Default, string? Help);

public sealed record ProcedureSection(string Code, string Title)
{
    public bool IsDrill => Code is ['D', >= '0' and <= '9', ..];
}

public sealed record ProcedureInfo(string Name, string Title, ProcedureKind Kind, IReadOnlyList<ProcedureParameter> Parameters, IReadOnlyList<ProcedureSection> Sections);

/// <summary>
/// 화면에서 부를 수 있는 프로시저 목록. 이름은 아래 목록에 있는 것만 허용하고,
/// 인자의 기본값 · 설명 · 구역은 서버에 배포된 프로시저 본문에서 읽는다 (프로시저를 고치면 화면도 따라간다).
/// </summary>
public sealed partial class ProcedureCatalog(DbaServers servers)
{
    private static readonly (string Name, ProcedureKind Kind, string Title)[] Known =
    [
        ("uspPerfHealth", ProcedureKind.Diagnostic, "서버 상태 / 오류 / 운영 작업"),
        ("uspPerfInstanceConfig", ProcedureKind.Diagnostic, "인스턴스 설정"),
        ("uspPerfCpu", ProcedureKind.Diagnostic, "CPU"),
        ("uspPerfMemory", ProcedureKind.Diagnostic, "메모리 / 버퍼 풀"),
        ("uspPerfIo", ProcedureKind.Diagnostic, "디스크 I/O"),
        ("uspPerfWaits", ProcedureKind.Diagnostic, "대기 통계"),
        ("uspPerfLocking", ProcedureKind.Diagnostic, "잠금 / 블로킹 / 교착 상태"),
        ("uspPerfQueryPlan", ProcedureKind.Diagnostic, "쿼리 / 실행 계획"),
        ("uspPerfQueryStore", ProcedureKind.Diagnostic, "Query Store"),
        ("uspPerfIndex", ProcedureKind.Diagnostic, "인덱스"),
        ("uspPerfStatistics", ProcedureKind.Diagnostic, "통계 정보"),
        ("uspPerfTransactionLog", ProcedureKind.Diagnostic, "트랜잭션 로그"),
        ("uspPerfTempDb", ProcedureKind.Diagnostic, "tempdb"),
        ("uspPerfSession", ProcedureKind.Diagnostic, "세션 / 연결"),
        ("uspPerfSnapshotDelta", ProcedureKind.Diagnostic, "구간 측정 (기다리는 동안의 증가분)"),
        ("uspMonComparePerf", ProcedureKind.Diagnostic, "평소 값과 성능 비교"),
        ("uspSecAudit", ProcedureKind.Diagnostic, "권한 점검 (sysadmin 필요)"),
        ("uspMaintBackup", ProcedureKind.Maintenance, "백업"),
        ("uspMaintRestoreTest", ProcedureKind.Maintenance, "복원 테스트"),
        ("uspMaintRestore", ProcedureKind.Maintenance, "다른 이름으로 복원 (특정 시점)"),
        ("uspMaintIntegrityCheck", ProcedureKind.Maintenance, "무결성 검사 (CHECKDB)"),
        ("uspMaintIndex", ProcedureKind.Maintenance, "인덱스 정리"),
        ("uspMaintStatistics", ProcedureKind.Maintenance, "통계 갱신"),
        ("uspMaintCleanupHistory", ProcedureKind.Maintenance, "이력 정리"),
        ("uspMaintLogFile", ProcedureKind.Maintenance, "로그 파일 크기"),
        ("uspMaintDatabaseOption", ProcedureKind.Maintenance, "DB 옵션"),
        ("uspMaintQueryStore", ProcedureKind.Maintenance, "Query Store 설정"),
        ("uspMonInstallJobs", ProcedureKind.Maintenance, "Agent 작업 등록"),
        ("uspSecGrantAccess", ProcedureKind.Maintenance, "최소 권한 주기"),
    ];

    public static IEnumerable<(string Name, string Title)> List(ProcedureKind kind)
        => Known.Where(p => p.Kind == kind).Select(p => (p.Name, p.Title));

    /// <summary>프로시저의 인자를 읽는다. 목록에 없는 이름이거나 서버에 없으면 Error 를 돌려준다.</summary>
    public async Task<(ProcedureInfo? Info, string? Error)> GetAsync(DbaServer server, string name, CancellationToken cancellationToken = default)
    {
        var known = Known.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (known.Name is null) return (null, $"화면에서 부를 수 없는 프로시저입니다: {name}");

        var result = await servers.ExecuteAsync(server, """
            SELECT	p.name, t = TYPE_NAME(p.user_type_id)
            FROM	sys.parameters AS p
            WHERE	p.object_id = OBJECT_ID(N'dbo.' + @name) AND p.parameter_id > 0 AND p.is_output = 0
            ORDER BY p.parameter_id;
            SELECT	OBJECT_DEFINITION(OBJECT_ID(N'dbo.' + @name)), IIF(OBJECT_ID(N'dbo.' + @name) IS NULL, 0, 1);
            """, parameters: [new("@name", known.Name)], timeoutSeconds: 30, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.Error is not null) return (null, result.Error);
        if (result.Tables[1].Rows[0][1] == "0") return (null, $"이 서버에 dbo.{known.Name} 이 없거나 실행 권한이 없습니다. CommonDB 를 최신으로 배포했는지 확인하세요.");

        var source = result.Tables[1].Rows[0][0] ?? "";
        var described = Describe(source);
        var parameters = result.Tables[0].Rows
            .Where(row => !string.Equals(row[0], "@Execute", StringComparison.OrdinalIgnoreCase))   // 실행 여부는 화면의 승인 절차만 정한다
            .Select(row => described.GetValueOrDefault(row[0]!) is { } d ? d with { Name = row[0]!, Type = row[1]! } : new ProcedureParameter(row[0]!, row[1]!, false, null, null))
            .ToList();
        var sections = SectionTitle().Matches(source).Select(m => new ProcedureSection(m.Groups[1].Value, Tidy(m.Groups[2].Value))).DistinctBy(s => s.Code).ToList();
        return (new ProcedureInfo(known.Name, known.Title, known.Kind, parameters, sections), null);
    }

    // 제목 뒤에 변수가 이어 붙는 PRINT 는 괄호가 닫히기 전에 끊긴다: "Query Store 상위 (최근 " → "Query Store 상위"
    private static string Tidy(string title)
    {
        var open = title.LastIndexOf('(');
        if (open > title.LastIndexOf(')')) title = title[..open];
        return title.Replace("DRILL:", "", StringComparison.Ordinal).Trim(' ', '/', '-', ':');
    }

    /// <summary>CREATE PROCEDURE 와 AS 사이의 인자 선언에서 기본값과 주석을 읽는다.</summary>
    internal static Dictionary<string, ProcedureParameter> Describe(string source)
    {
        var found = new Dictionary<string, ProcedureParameter>(StringComparer.OrdinalIgnoreCase);
        var header = Header().Match(source);
        if (!header.Success) return found;
        foreach (Match m in Declaration().Matches(header.Groups[1].Value))
        {
            var help = m.Groups["help"].Value.Trim();
            found[m.Groups["name"].Value] = new ProcedureParameter(m.Groups["name"].Value, m.Groups["type"].Value, !m.Groups["default"].Success,
                m.Groups["default"].Success ? m.Groups["default"].Value : null, help.Length == 0 ? null : help);
        }

        return found;
    }

    [GeneratedRegex(@"CREATE\s+(?:OR\s+ALTER\s+)?PROCEDURE\s+\S+(.*?)^\s*AS\s*$", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Multiline)]
    private static partial Regex Header();

    [GeneratedRegex(@"^[ \t]*(?<name>@\w+)[ \t]+(?<type>\w+(?:\([^)]*\))?)[ \t]*(?:=[ \t]*(?<default>N?'(?:[^']|'')*'|[^\s,]+))?[ \t]*(?:OUTPUT)?[ \t]*,?[ \t]*(?:--(?<help>[^\r\n]*))?\r?$", RegexOptions.IgnoreCase | RegexOptions.Multiline)]
    private static partial Regex Declaration();

    // "=== [A] 제목" 만 구역이다. "===== [05] …" 는 프로시저 전체의 제목. 동적 SQL 안에서는 따옴표가 두 개다
    [GeneratedRegex(@"PRINT\s*\(?\s*N'{1,2}=== \[([A-Z0-9]+)\] (?!건너뜀)([^'=]*)")]
    private static partial Regex SectionTitle();
}
