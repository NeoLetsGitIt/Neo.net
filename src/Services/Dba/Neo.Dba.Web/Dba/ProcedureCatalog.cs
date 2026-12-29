namespace Neo.Dba.Web.Dba;

public enum ProcedureKind { Diagnostic, Maintenance }

/// <param name="Required">기본값이 없는 인자.</param>
/// <param name="Default">서버에 적힌 기본값 그대로 (예: NULL, 'FULL', 1).</param>
/// <param name="Help">인자 옆 주석.</param>
public sealed record ProcedureParameter(string Name, string Type, bool Required, string? Default, string? Help);

public sealed record ProcedureSection(string Code, string Title)
{
    public bool IsDrill => Code is ['D', >= '0' and <= '9', ..];
}

public sealed record ProcedureInfo(string Name, string Title, ProcedureKind Kind, IReadOnlyList<ProcedureParameter> Parameters, IReadOnlyList<ProcedureSection> Sections)
{
    /// <summary>서버에 선언된 순서대로 모든 인자의 이름. <see cref="Parameters"/> 에서 빠진 실행 여부 인자도 있다.</summary>
    public IReadOnlyList<string> Arguments { get; init; } = [];
}

/// <summary>
/// 화면에서 부를 수 있는 프로시저 목록. 이름은 아래 목록에 있는 것만 허용하고,
/// 인자의 기본값 · 설명 · 구역은 서버에 배포된 프로시저에서 읽는다 (프로시저를 고치면 화면도 따라간다).
/// </summary>
public sealed class ProcedureCatalog(DbaServers servers)
{
    // 이름은 SQL Server 기준. 다른 DB 의 이름은 DbaDialect.Name 이 만든다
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

    /// <summary>서버 화면의 상태 점검. 목록에는 없지만 Query · Background 는 보여 준다.</summary>
    public const string CollectHealth = "uspMonCollectHealth";

    // SQL Server 에만 있는 것
    private static readonly string[] SqlServerOnly =
        ["uspMonComparePerf", "uspMonInstallJobs"];

    // 같은 자리를 다른 기능이 맡는 것
    private static readonly Dictionary<string, string> PostgreSqlTitles = new()
    {
        ["uspPerfMemory"] = "메모리 / 공유 버퍼",
        ["uspPerfQueryStore"] = "쿼리 통계 (pg_stat_statements)",
        ["uspPerfTransactionLog"] = "트랜잭션 / WAL",
        ["uspPerfTempDb"] = "임시 공간",
        ["uspMaintBackup"] = "백업 (pg_dump 명령 만들기)",
        ["uspMaintRestoreTest"] = "복원 시험 (명령 만들기)",
        ["uspMaintRestore"] = "다른 이름으로 복원 (명령 만들기)",
        ["uspSecAudit"] = "권한 점검",
        ["uspMaintIntegrityCheck"] = "무결성 검사 (amcheck)",
        ["uspMaintLogFile"] = "WAL 정리",
        ["uspMaintDatabaseOption"] = "서버 · DB 설정",
        ["uspMaintQueryStore"] = "쿼리 통계 정리 (pg_stat_statements)",
    };

    private static readonly Dictionary<string, string> MySqlTitles = new()
    {
        ["uspPerfHealth"] = "서버 상태 / 오류 / 복제",
        ["uspPerfMemory"] = "메모리 / 버퍼 풀",
        ["uspPerfQueryPlan"] = "문장 / 프로시저 통계",
        ["uspPerfQueryStore"] = "문장 통계 분석 (performance_schema)",
        ["uspPerfTransactionLog"] = "트랜잭션 / redo log / binlog",
        ["uspPerfTempDb"] = "임시 테이블",
        ["uspMaintBackup"] = "백업 (mysqldump 명령 만들기)",
        ["uspMaintRestoreTest"] = "복원 시험 (명령 만들기)",
        ["uspMaintRestore"] = "다른 이름으로 복원 (명령 만들기)",
        ["uspSecAudit"] = "권한 점검",
        ["uspMaintIntegrityCheck"] = "무결성 검사 (CHECK TABLE)",
        ["uspMaintIndex"] = "테이블 다시 만들기 (빈 공간 정리)",
        ["uspMaintLogFile"] = "binlog 정리",
        ["uspMaintDatabaseOption"] = "서버 설정",
        ["uspMaintQueryStore"] = "문장 통계 비우기 (performance_schema)",
    };

    private static readonly Dictionary<string, string> MariaDbTitles = new(MySqlTitles) { ["uspMaintBackup"] = "백업 (mariadb-dump 명령 만들기)" };

    /// <summary>이 종류의 DB 에서 부를 수 있는 프로시저 (그 DB 의 이름).</summary>
    public static IEnumerable<(string Name, string Title)> List(DbaServer server, ProcedureKind kind)
        => For(server).Where(p => p.Kind == kind).Select(p => (p.Name, p.Title));

    /// <param name="canonical">SQL Server 기준 이름.</param>
    public static bool Has(DbaServer server, string canonical) => For(server).Any(p => p.Name == DbaDialect.Of(server).Name(canonical));

    /// <summary><paramref name="from"/> 의 프로시저 이름을 <paramref name="to"/> 의 이름으로. 그 DB 에 없으면 null.</summary>
    public static string? Translate(DbaServer from, DbaServer to, string? name)
        => Known.FirstOrDefault(p => DbaDialect.Of(from).Name(p.Name) == name).Name is { } canonical && Has(to, canonical) ? DbaDialect.Of(to).Name(canonical) : null;

    /// <summary>SQL Server 기준 이름. 배경지식 파일의 이름이다.</summary>
    public static string? Canonical(DbaServer server, string name)
        => Known.Select(p => p.Name).Append(CollectHealth).FirstOrDefault(p => string.Equals(DbaDialect.Of(server).Name(p), name, StringComparison.OrdinalIgnoreCase));

    /// <summary>서버에 연결하지 않고 빌드 때 넣어 둔 스크립트에서 읽는다. 목록에 없는 이름이면 null.</summary>
    public static ProcedureInfo? Offline(DbaServer server, string name)
    {
        var dialect = DbaDialect.Of(server);
        var known = For(server).Append((Name: dialect.Name(CollectHealth), Kind: ProcedureKind.Diagnostic, Title: "상태 점검"))
            .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (known.Name is null || ScriptLibrary.Of(server.Engine).Find(known.Name) is not { } script) return null;
        var (parameters, sections) = dialect.Describe(script);
        return Create(dialect, known, parameters, sections);
    }

    /// <summary>서버에서 읽고, 연결되지 않거나 CommonDB 가 없으면 스크립트에서 읽는다 (Offline = true, 실행할 수 없다).</summary>
    public async Task<(ProcedureInfo? Info, string? Error, bool Offline)> GetOrOfflineAsync(DbaServer server, string name, CancellationToken cancellationToken = default)
    {
        if (DbaServers.IsOffline(server)) return Offline(server, name) is { } only ? (only, null, true) : (null, $"없는 작업입니다: {name}", true);
        var (info, error) = await GetAsync(server, name, cancellationToken).ConfigureAwait(false);
        return info is null ? (Offline(server, name), error, true) : (info, null, false);
    }

    private static ProcedureInfo Create(
        DbaDialect dialect, (string Name, ProcedureKind Kind, string Title) known, IReadOnlyList<ProcedureParameter> parameters, IReadOnlyList<ProcedureSection> sections)
    {
        string[] arguments = [.. parameters.Select(p => p.Name)];
        // 실행 여부는 화면의 승인 절차만 정한다
        parameters = [.. parameters.Where(p => !string.Equals(p.Name, dialect.ExecuteParameter, StringComparison.OrdinalIgnoreCase))];
        return new ProcedureInfo(known.Name, known.Title, known.Kind, parameters, sections) { Arguments = arguments };
    }

    private static IEnumerable<(string Name, ProcedureKind Kind, string Title)> For(DbaServer server) => server.Engine switch
    {
        DbaEngine.SqlServer => Known,
        DbaEngine.PostgreSql => For(server, PostgreSqlTitles),
        DbaEngine.MySql => For(server, MySqlTitles),
        DbaEngine.MariaDb => For(server, MariaDbTitles),
        _ => throw new ArgumentOutOfRangeException(nameof(server), server.Engine, "지원하지 않는 DB 종류입니다."),
    };

    private static IEnumerable<(string Name, ProcedureKind Kind, string Title)> For(DbaServer server, Dictionary<string, string> titles)
        => Known.Where(p => !SqlServerOnly.Contains(p.Name)).Select(p => (DbaDialect.Of(server).Name(p.Name), p.Kind, titles.GetValueOrDefault(p.Name, p.Title)));

    /// <summary>프로시저의 인자를 읽는다. 목록에 없는 이름이거나 서버에 없으면 Error 를 돌려준다.</summary>
    public async Task<(ProcedureInfo? Info, string? Error)> GetAsync(DbaServer server, string name, CancellationToken cancellationToken = default)
    {
        var known = For(server).FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (known.Name is null) return (null, $"화면에서 부를 수 없는 프로시저입니다: {name}");

        var dialect = DbaDialect.Of(server);
        var result = await servers.ExecuteAsync(server, dialect.DescribeQuery, [new("name", known.Name)], timeoutSeconds: 30, cancellationToken: cancellationToken).ConfigureAwait(false);
        if (result.Error is not null) return (null, result.Error);
        if (dialect.Describe(known.Name, result.Tables) is not var (parameters, sections))
            return (null, $"이 서버에 {known.Name} 이 없거나 실행 권한이 없습니다. CommonDB 를 최신으로 배포했는지 확인하세요.");

        return (Create(dialect, known, parameters, sections), null);
    }
}
