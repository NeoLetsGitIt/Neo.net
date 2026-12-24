using System.Data;
using System.Data.Common;
using MySqlConnector;
using Neo.Data;
using Neo.Data.MariaDB;
using Neo.Data.MySql;
using Neo.Data.PostgreSql;
using Neo.Data.Procedures;
using Neo.Data.Sql;
using Npgsql;
using NpgsqlTypes;

namespace Neo.Config.Tests;

/// <summary>PostgreSQL · MySQL · MariaDB dialect: 이름 · 호출 · SQLSTATE → 결과 코드 (DB 없이 명령만).</summary>
public sealed class EngineProcedureDialectTests
{
    private static readonly ProcedureCall Insert = new(
        "Config", "InsertServer", "dbo",
        [
            new("server_type", DbType.Byte),
            new("host_name", DbType.String, Size: 100),
            new("server_no", DbType.Int32),
            new("config_server_id", DbType.Int32, Direction: ProcParamDirection.Output),
        ],
        ErrorDomain.Empty("CF"), "ConfigServer");

    [Fact]
    public void Postgresql_selects_from_the_function_with_named_arguments()
    {
        using var command = new NpgsqlCommand();
        new PostgreSqlProcedureDialect().Prepare(command, Insert, new ProcArgs { ["server_type"] = (byte)1, ["host_name"] = "web-01" });

        // 인자가 없는 server_no 는 함수 DEFAULT, OUTPUT 은 결과 행의 열이라 보내지 않는다
        Assert.Equal("SELECT * FROM usp_config_insert_server(p_server_type => @p_server_type, p_host_name => @p_host_name)", command.CommandText);
        Assert.Equal((short)1, command.Parameters["p_server_type"].Value);                       // uint8 → smallint
        Assert.Equal(NpgsqlDbType.Unknown, command.Parameters["p_host_name"].NpgsqlDbType);      // 함수 파라미터 타입(text · json …)으로 해석
    }

    [Fact]
    public void Mysql_calls_with_every_input_in_order()
    {
        using var command = new MySqlCommand();
        new MySqlProcedureDialect().Prepare(command, Insert, new ProcArgs { ["server_type"] = (byte)1, ["host_name"] = "web-01" });

        Assert.Equal("CALL usp_config_insert_server(@p_server_type, @p_host_name, @p_server_no)", command.CommandText);
        Assert.Equal(DBNull.Value, command.Parameters["@p_server_no"].Value);   // 기본값이 없어 NULL 을 보낸다 (프로시저가 NULL 을 기본값으로)
    }

    [Fact]
    public void Name_overrides_win_per_provider()
    {
        var call = Insert with { Name = "GetValue" };
        call = call with { NameOverrides = new Dictionary<DbProvider, string> { [DbProvider.MariaDb] = "usp_value_get" } };
        Assert.Equal("usp_config_get_value", call.SnakeName(DbProvider.MySql));
        Assert.Equal("usp_value_get", call.SnakeName(DbProvider.MariaDb));
        Assert.Equal("usp_config_get_server_by_host_name_server_type", (Insert with { Name = "GetServerByHostNameServerType" }).SnakeName(DbProvider.PostgreSql));
    }

    [Theory]
    [InlineData("CF002", 2)]
    [InlineData("CF004", 4)]
    [InlineData("CF003", 3)]
    public void Domain_sqlstate_becomes_a_result_code(string state, int code)
    {
        using var command = new MySqlCommand();
        var raised = new MariaDbProcedureDialect().Raised(new StateException(state, "잘못된 경로"), command, Insert, []);
        Assert.Equal(new RaisedCode(code, "잘못된 경로"), raised);
    }

    [Theory]
    [InlineData("23505")]   // 다른 SQLSTATE
    [InlineData("CF000")]   // 코드 0 은 성공 — 예외로 올 수 없다
    [InlineData("XX")]
    [InlineData(null)]
    public void Other_sqlstates_are_not_result_codes(string? state)
    {
        using var command = new NpgsqlCommand();
        Assert.Null(new PostgreSqlProcedureDialect().Raised(new StateException(state, "x"), command, Insert, []));
    }

    [Fact]
    public void Postgresql_unique_violation_is_a_conflict_and_message_text_is_used()
    {
        var dialect = new PostgreSqlProcedureDialect();
        var duplicate = new PostgresException("중복", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation);
        Assert.Equal("duplicate", ((IProcedureDialect)dialect).Translate(duplicate, Insert)!.Code);

        using var command = new NpgsqlCommand();
        var raised = dialect.Raised(new PostgresException("p_config_path 가 필요합니다.", "ERROR", "ERROR", "CF002"), command, Insert, []);
        Assert.Equal(new RaisedCode(2, "p_config_path 가 필요합니다."), raised);   // "CF002: …" 가 아니라 메시지만
    }

    [Theory]
    [InlineData("23505", DbErrorKind.Duplicate, "duplicate")]
    [InlineData("23503", DbErrorKind.Reference, "reference")]
    [InlineData("23514", DbErrorKind.Check, "check")]
    [InlineData("CF002", DbErrorKind.None, null)]
    public void Ef_and_procedures_share_one_error_classifier(string state, DbErrorKind kind, string? code)
    {
        var exception = new StateException(state, "x");
        Assert.Equal(kind, DbErrors.Classify(new InvalidOperationException("바깥", exception)));   // EF 는 DbUpdateException 으로 감싼다
        Assert.Equal(code, ((IProcedureDialect)new MySqlProcedureDialect()).Translate(exception, Insert)?.Code);
    }

    [Fact]
    public void Dialects_read_outputs_from_the_row()
    {
        Assert.True(new PostgreSqlProcedureDialect().OutputsInRow);
        Assert.True(new MySqlProcedureDialect().OutputsInRow);
        Assert.False(new Neo.Data.SqlServer.SqlServerProcedureDialect().OutputsInRow);
    }

    private sealed class StateException(string? state, string message) : DbException(message)
    {
        public override string? SqlState => state;
    }
}
