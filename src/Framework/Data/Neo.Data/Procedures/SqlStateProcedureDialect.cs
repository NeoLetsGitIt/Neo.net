using System.Data;
using System.Data.Common;
using System.Globalization;
using System.Text;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.Data.Procedures;

/// <summary>PostgreSQL · MySQL 이름 규칙 (생성기의 Naming 과 같은 규칙).</summary>
public static class ProcedureNames
{
    /// <summary>ConfigServer → config_server, GetServerByHostName → get_server_by_host_name</summary>
    public static string ToSnake(string pascal)
    {
        var sb = new StringBuilder(pascal.Length + 4);
        for (var i = 0; i < pascal.Length; i++)
        {
            var c = pascal[i];
            if (char.IsUpper(c))
            {
                var prevLower = i > 0 && (char.IsLower(pascal[i - 1]) || char.IsDigit(pascal[i - 1]));
                var nextLower = i + 1 < pascal.Length && char.IsLower(pascal[i + 1]);
                if (i > 0 && (prevLower || (nextLower && char.IsUpper(pascal[i - 1]))))
                    sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>논리 이름 → PostgreSQL · MySQL 파라미터 이름: host_name → p_host_name</summary>
    public static string Parameter(string logicalName) => "p_" + logicalName;
}

/// <summary>
/// 결과 코드를 SQLSTATE 로 알리는 엔진(PostgreSQL · MySQL · MariaDB)의 공통 규칙 (docs/ENTITY_CODEGEN.md §8 · §9):
/// SQLSTATE <c>&lt;접두어&gt;00n</c> → 코드 n, OUTPUT 은 첫 결과 행의 열, RETURN 값은 없다.
/// </summary>
public abstract class SqlStateProcedureDialect : IProcedureDialect
{
    public abstract DbProvider Provider { get; }

    public bool OutputsInRow => true;

    public abstract void Prepare(DbCommand command, ProcedureCall call, ProcArgs args);

    /// <summary>결과 코드는 예외(SQLSTATE)로만 오고, OUTPUT 은 실행기가 결과 행에서 읽었다.</summary>
    public int Complete(DbCommand command, ProcedureCall call, ProcArgs args) => ErrorDomain.Success;

    public Error? Translate(DbException exception, ProcedureCall call)
        => IsDuplicate(exception) ? Error.Conflict("duplicate", NeoText.Get("neo.error.duplicate"))
            : IsReferenceViolation(exception) ? Error.Conflict("reference", NeoText.Get("neo.error.reference"))
            : IsCheckViolation(exception) ? new Error("check", NeoText.Get("neo.error.check"), ErrorType.Validation)
            : null;

    public RaisedCode? Raised(DbException exception, DbCommand command, ProcedureCall call, ProcArgs args)
    {
        var state = exception.SqlState;
        var prefix = call.Errors.Prefix;
        if (state is null || state.Length <= prefix.Length || !state.StartsWith(prefix, StringComparison.Ordinal)) return null;
        if (!int.TryParse(state.AsSpan(prefix.Length), NumberStyles.None, CultureInfo.InvariantCulture, out var code) || code == ErrorDomain.Success)
            return null;
        return new RaisedCode(code, MessageOf(exception));
    }

    public virtual string Describe(DbCommand command) => command.CommandText;

    /// <summary>유니크 키 위반 (PostgreSQL 23505 · MySQL 1062).</summary>
    protected abstract bool IsDuplicate(DbException exception);

    /// <summary>외래 키 위반 — 참조 대상 없음 · 참조하는 행이 있어 삭제 불가 (PostgreSQL 23503 · MySQL 1451 · 1452).</summary>
    protected abstract bool IsReferenceViolation(DbException exception);

    /// <summary>CHECK 제약 위반 → Validation(check, 400). 기본은 SQLSTATE 23514 (PostgreSQL) — MySQL · MariaDB 는 오류 번호로 덮어쓴다.</summary>
    protected virtual bool IsCheckViolation(DbException exception) => exception.SqlState == "23514";

    /// <summary>프로시저가 알린 메시지 (드라이버가 덧붙인 SQLSTATE 등은 뺀다).</summary>
    protected virtual string MessageOf(DbException exception) => exception.Message;

    /// <summary>파라미터 값: null → DBNull, enum → 기반 정수.</summary>
    protected static object ToDb(object? value) => value switch
    {
        null => DBNull.Value,
        Enum e => Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), CultureInfo.InvariantCulture),
        _ => value,
    };
}

/// <summary>
/// MySQL · MariaDB: <c>CALL usp_x(@p_a, @p_b, …)</c>. 프로시저 파라미터에 기본값이 없으므로 모든 입력을 기술자 순서대로 보내고
/// 인자가 없으면 NULL 을 보낸다 (프로시저가 NULL 을 기본값으로 다룬다). OUTPUT 파라미터는 보내지 않는다 — 결과 행으로 온다.
/// </summary>
public abstract class CallProcedureDialect : SqlStateProcedureDialect
{
    public override void Prepare(DbCommand command, ProcedureCall call, ProcArgs args)
    {
        command.CommandType = CommandType.Text;
        var names = new List<string>();
        foreach (var p in call.Parameters.Where(p => p.Direction != ProcParamDirection.Output))
        {
            var parameter = command.CreateParameter();
            parameter.ParameterName = "@" + ProcedureNames.Parameter(p.Name);
            parameter.Value = ToDb(args.GetValueOrDefault(p.Name));
            command.Parameters.Add(parameter);
            names.Add(parameter.ParameterName);
        }
        command.CommandText = $"CALL {call.SnakeName(Provider)}({string.Join(", ", names)})";
    }
}
