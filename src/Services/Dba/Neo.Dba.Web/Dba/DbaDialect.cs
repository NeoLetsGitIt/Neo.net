using System.Data.Common;

namespace Neo.Dba.Web.Dba;

public enum DbaEngine { SqlServer, PostgreSql, MySql, MariaDb }

/// <summary>
/// DB 종류마다 다른 것: 연결, 프로시저 부르는 법과 인자 읽는 법, 상태 점검 기록을 읽는 쿼리.
/// 프로시저 이름은 SQL Server 의 것을 기준 이름으로 쓰고(uspMaintBackup), <see cref="Name"/> 이 그 DB 의 이름(usp_maint_backup)으로 바꾼다.
/// </summary>
public abstract class DbaDialect
{
    private static readonly SqlServerDialect SqlServer = new();
    private static readonly PostgreSqlDialect PostgreSql = new();
    private static readonly MySqlDialect MySql = new("MySQL", "mysql", DbaEngine.MySql);
    private static readonly MySqlDialect MariaDb = new("MariaDB", "mariadb", DbaEngine.MariaDb);

    public static DbaDialect Of(DbaServer server) => server.Engine switch
    {
        DbaEngine.SqlServer => SqlServer,
        DbaEngine.PostgreSql => PostgreSql,
        DbaEngine.MySql => MySql,
        DbaEngine.MariaDb => MariaDb,
        _ => throw new ArgumentOutOfRangeException(nameof(server), server.Engine, "지원하지 않는 DB 종류입니다."),
    };

    public abstract string DisplayName { get; }

    /// <summary>SQL 을 직접 실행할 때 쓰는 프로그램.</summary>
    public abstract string Client { get; }

    /// <summary>실행 여부를 정하는 인자. 화면의 승인 절차만 값을 준다.</summary>
    public string ExecuteParameter => Parameter("Execute");

    /// <summary>점검을 예약해 주는 것이 서버에 없으면 DBA 화면이 이 간격(분)으로 점검한다. 0 = 하지 않음.</summary>
    public abstract int DefaultCollectMinutes { get; }

    /// <summary>기준 이름 → 이 DB 의 프로시저 이름.</summary>
    public abstract string Name(string canonical);

    /// <summary>기준 인자 이름(Databases) → 이 DB 의 인자 이름(@Databases, p_databases).</summary>
    public abstract string Parameter(string canonical);

    /// <param name="onMessage">두 번째 값이 true 면 다음 결과셋의 제목으로 쓴다.</param>
    public abstract DbConnection Connect(string connectionString, Action<string, bool> onMessage);

    public abstract void AddText(DbCommand command, string name, string value);

    /// <summary>프로시저를 부르는 명령으로 만든다. <paramref name="values"/> 의 이름은 <paramref name="info"/> 에 있는 것이거나 <see cref="ExecuteParameter"/> 다.</summary>
    public abstract void PrepareCall(DbCommand command, ProcedureInfo info, IReadOnlyCollection<KeyValuePair<string, string>> values);

    /// <summary>
    /// 결과셋 3개: 마지막 점검 (시각, 몇 분 전) 1행 / 점검 항목 (코드, 대상, 심각도, 판정) /
    /// 최근 7일에 성공하지 않은 유지보수 (시작, 프로시저, DB, 단계, 상태, 오류).
    /// </summary>
    public abstract string HealthQuery { get; }

    public abstract string CollectCommand { get; }

    /// <summary>인자(실행 여부 포함)와 구역을 서버에서 읽는 쿼리. 인자 하나 @name 을 받는다.</summary>
    public abstract string DescribeQuery { get; }

    /// <summary><see cref="DescribeQuery"/> 의 결과를 읽는다. 서버에 프로시저가 없으면 null.</summary>
    public abstract (IReadOnlyList<ProcedureParameter> Parameters, IReadOnlyList<ProcedureSection> Sections)? Describe(string name, IReadOnlyList<ResultTable> tables);

    /// <summary>서버 대신 빌드 때 넣어 둔 스크립트에서 읽는다. CommonDB 가 없는 서버의 Query · Background 에 쓴다.</summary>
    public abstract (IReadOnlyList<ProcedureParameter> Parameters, IReadOnlyList<ProcedureSection> Sections) Describe(ScriptObject script);
}
