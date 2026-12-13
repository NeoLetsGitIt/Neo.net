using System.Data;
using System.Data.Common;
using Neo.Data.Procedures;
using Npgsql;
using NpgsqlTypes;

namespace Neo.Data.PostgreSql;

/// <summary>
/// PostgreSQL 저장 프로시저(함수) 호출 규칙 (docs/ENTITY_CODEGEN.md §9):
/// <c>SELECT * FROM usp_config_get_server(p_config_server_id =&gt; @p_config_server_id)</c> — 이름 붙인 인자로 넘긴 입력만 보내
/// 함수의 DEFAULT 가 쓰인다. 스키마는 붙이지 않는다 (search_path). OUTPUT 은 결과 행의 열, 도메인 오류는 SQLSTATE <c>CF00n</c>,
/// 유니크 위반 23505 → Conflict(duplicate), 외래 키 위반 23503 → Conflict(reference).
/// </summary>
public sealed class PostgreSqlProcedureDialect : SqlStateProcedureDialect
{
    public override DbProvider Provider => DbProvider.PostgreSql;

    public override void Prepare(DbCommand command, ProcedureCall call, ProcArgs args)
    {
        command.CommandType = CommandType.Text;
        var arguments = new List<string>();
        foreach (var p in call.Parameters.Where(p => p.Direction != ProcParamDirection.Output))
        {
            if (!args.TryGetValue(p.Name, out var value)) continue;   // 함수의 DEFAULT 를 쓴다

            var name = ProcedureNames.Parameter(p.Name);
            var parameter = new NpgsqlParameter { ParameterName = name, Value = ToPg(value) };
            // 문자열은 타입을 정하지 않고 보낸다 → 함수의 파라미터 타입(text · varchar · json)으로 해석된다 (text → json 은 암시 변환이 없다)
            if (value is string or null) parameter.NpgsqlDbType = NpgsqlDbType.Unknown;
            command.Parameters.Add(parameter);
            arguments.Add($"{name} => @{name}");
        }
        command.CommandText = $"SELECT * FROM {call.SnakeName(Provider)}({string.Join(", ", arguments)})";
    }

    protected override bool IsDuplicate(DbException exception) => exception is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };

    protected override bool IsReferenceViolation(DbException exception) => exception is PostgresException { SqlState: PostgresErrorCodes.ForeignKeyViolation };

    protected override string MessageOf(DbException exception) => exception is PostgresException pg ? pg.MessageText : exception.Message;

    /// <summary>byte(uint8)는 smallint 로 (PostgreSQL 에 1바이트 정수가 없다).</summary>
    private static object ToPg(object? value) => value switch
    {
        byte b => (short)b,
        sbyte s => (short)s,
        _ => ToDb(value) is byte e ? (short)e : ToDb(value),
    };
}
