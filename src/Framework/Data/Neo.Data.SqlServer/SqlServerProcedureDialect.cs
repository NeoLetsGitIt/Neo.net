using System.Data;
using System.Data.Common;
using System.Text;
using Microsoft.Data.SqlClient;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Data.Procedures;

namespace Neo.Data.SqlServer;

/// <summary>
/// SQL Server 저장 프로시저 호출 규칙:
/// 이름 <c>[스키마].[usp&lt;도메인&gt;&lt;이름&gt;]</c>, 파라미터 <c>@PascalCase</c>, 결과 코드 = RETURN 값, 유니크 위반(2601 · 2627) → Conflict(duplicate), 외래 키 위반(547) → Conflict(reference).
/// </summary>
public sealed class SqlServerProcedureDialect : IProcedureDialect
{
    private const string ReturnValue = "@RETURN_VALUE";

    public DbProvider Provider => DbProvider.SqlServer;

    public bool OutputsInRow => false;

    /// <summary>config_server_id → @ConfigServerId (생성기의 Naming.SqlServerParam 과 같은 규칙)</summary>
    public static string ParameterName(string logicalName)
    {
        var sb = new StringBuilder("@", logicalName.Length + 1);
        foreach (var part in logicalName.Split('_', StringSplitOptions.RemoveEmptyEntries))
            sb.Append(char.ToUpperInvariant(part[0])).Append(part.AsSpan(1));
        return sb.ToString();
    }

    public static string ProcedureName(ProcedureCall call)
        => call.NameOverrides?.TryGetValue(DbProvider.SqlServer, out var name) == true
            ? name
            : $"[{call.Schema}].[usp{call.Domain}{call.Name}]";

    public void Prepare(DbCommand command, ProcedureCall call, ProcArgs args)
    {
        command.CommandType = CommandType.StoredProcedure;
        command.CommandText = ProcedureName(call);

        foreach (var p in call.Parameters)
        {
            var hasValue = args.TryGetValue(p.Name, out var value);
            if (p.Direction == ProcParamDirection.Input && !hasValue) continue;   // SP 기본값을 쓴다

            var parameter = command.CreateParameter();
            parameter.ParameterName = ParameterName(p.Name);
            parameter.DbType = p.Type;
            parameter.Direction = p.Direction switch
            {
                ProcParamDirection.Output => ParameterDirection.Output,
                ProcParamDirection.InputOutput => ParameterDirection.InputOutput,
                _ => ParameterDirection.Input,
            };
            if (p.Size != 0) parameter.Size = p.Size;
            if (p.Precision != 0) parameter.Precision = p.Precision;
            if (p.Scale != 0) parameter.Scale = p.Scale;
            parameter.Value = p.Direction == ProcParamDirection.Output ? DBNull.Value : ToDb(value);
            command.Parameters.Add(parameter);
        }

        var returnValue = command.CreateParameter();
        returnValue.ParameterName = ReturnValue;
        returnValue.DbType = DbType.Int32;
        returnValue.Direction = ParameterDirection.ReturnValue;
        command.Parameters.Add(returnValue);
    }

    public int Complete(DbCommand command, ProcedureCall call, ProcArgs args)
    {
        foreach (var p in call.Parameters.Where(p => p.Direction != ProcParamDirection.Input))
        {
            var name = ParameterName(p.Name);
            if (command.Parameters.Contains(name))
                args[p.Name] = command.Parameters[name].Value is DBNull ? null : command.Parameters[name].Value;
        }

        return command.Parameters[ReturnValue].Value is int code ? code : ErrorDomain.Success;
    }

    public Error? Translate(DbException exception, ProcedureCall call)
        => exception is SqlException { Number: 2601 or 2627 } ? Error.Conflict("duplicate", NeoText.Get("neo.error.duplicate"))
            : IsReferenceViolation(exception) ? Error.Conflict("reference", NeoText.Get("neo.error.reference"))
            : IsCheckViolation(exception) ? new Error("check", NeoText.Get("neo.error.check"), ErrorType.Validation)
            : null;

    /// <summary>CHECK 제약 위반 (547 중 FOREIGN KEY · REFERENCE 가 아닌 것) → Validation(check, 400). 생성 SP 의 CATCH 는 CHECK 가 있는 엔티티에서 다시 던진다.</summary>
    public static bool IsCheckViolation(Exception exception)
        => exception is SqlException { Number: 547 } sql && !IsReferenceViolation(exception)
            && sql.Message.Contains("CHECK", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 외래 키 위반 (547). 547 은 CHECK 위반과 번호가 같으므로 메시지의 제약 종류(FOREIGN KEY · REFERENCE)로 가른다 —
    /// 이 두 낱말은 서버 언어가 바뀌어도 메시지에 그대로 남는다. 생성 SP 의 CATCH 도 같은 규칙으로 다시 던진다.
    /// </summary>
    public static bool IsReferenceViolation(Exception exception)
        => exception is SqlException { Number: 547 } sql
            && (sql.Message.Contains("FOREIGN KEY", StringComparison.OrdinalIgnoreCase) || sql.Message.Contains("REFERENCE", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// RAISERROR · THROW 의 사용자 메시지(번호 50000 이상, 심각도 16 이하)만 담긴 예외면 RETURN 값을 읽는다 —
    /// 이런 예외 뒤에도 SqlClient 는 RETURN 값 · OUTPUT 을 채운다. 코드가 0(또는 없음)이면 null (진짜 실패).
    /// </summary>
    public RaisedCode? Raised(DbException exception, DbCommand command, ProcedureCall call, ProcArgs args)
    {
        if (exception is not SqlException sql || sql.Errors.Count == 0
            || !sql.Errors.Cast<SqlError>().All(e => e.Number >= 50000 && e.Class <= 16))
            return null;

        var code = Complete(command, call, args);
        return code == ErrorDomain.Success
            ? null
            : new RaisedCode(code, string.Join(Environment.NewLine, sql.Errors.Cast<SqlError>().Select(e => e.Message)));
    }

    public string Describe(DbCommand command)
    {
        var parameters = command.Parameters.Cast<DbParameter>()
            .Where(p => p.Direction != ParameterDirection.ReturnValue)
            .Select(p => p.Direction == ParameterDirection.Input ? p.ParameterName : $"{p.ParameterName} OUTPUT");
        return $"EXEC {command.CommandText} {string.Join(", ", parameters)}".TrimEnd();
    }

    private static object ToDb(object? value) => value switch
    {
        null => DBNull.Value,
        Enum e => Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), System.Globalization.CultureInfo.InvariantCulture),
        _ => value,
    };
}
