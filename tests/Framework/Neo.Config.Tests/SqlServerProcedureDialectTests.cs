using System.Data;
using Microsoft.Data.SqlClient;
using Neo.Data;
using Neo.Data.Procedures;
using Neo.Data.SqlServer;

namespace Neo.Config.Tests;

/// <summary>SQL Server dialect: 이름 · 파라미터 · 결과 코드 (DB 없이 SqlCommand 만).</summary>
public sealed class SqlServerProcedureDialectTests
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

    private readonly SqlServerProcedureDialect _dialect = new();

    [Fact]
    public void Prepare_builds_the_sql_server_call()
    {
        using var command = new SqlCommand();
        _dialect.Prepare(command, Insert, new ProcArgs { ["server_type"] = (byte)1, ["host_name"] = "web-01" });

        Assert.Equal(CommandType.StoredProcedure, command.CommandType);
        Assert.Equal("[dbo].[uspConfigInsertServer]", command.CommandText);
        Assert.Equal(["@ServerType", "@HostName", "@ConfigServerId", "@RETURN_VALUE"],
            command.Parameters.Cast<SqlParameter>().Select(p => p.ParameterName));   // 인자가 없는 @ServerNo 는 SP 기본값을 쓴다
        Assert.Equal(100, command.Parameters["@HostName"].Size);
        Assert.Equal(ParameterDirection.Output, command.Parameters["@ConfigServerId"].Direction);
        Assert.Equal(ParameterDirection.ReturnValue, command.Parameters["@RETURN_VALUE"].Direction);
        Assert.Equal("EXEC [dbo].[uspConfigInsertServer] @ServerType, @HostName, @ConfigServerId OUTPUT", _dialect.Describe(command));
    }

    [Fact]
    public void Null_argument_is_sent_as_db_null()
    {
        using var command = new SqlCommand();
        _dialect.Prepare(command, Insert, new ProcArgs { ["server_type"] = (byte)1, ["host_name"] = "h", ["server_no"] = null });

        Assert.Equal(DBNull.Value, command.Parameters["@ServerNo"].Value);
    }

    [Fact]
    public void Complete_reads_return_code_and_outputs()
    {
        using var command = new SqlCommand();
        var args = new ProcArgs { ["server_type"] = (byte)1, ["host_name"] = "h" };
        _dialect.Prepare(command, Insert, args);
        command.Parameters["@ConfigServerId"].Value = 42;
        command.Parameters["@RETURN_VALUE"].Value = 3;

        Assert.Equal(3, _dialect.Complete(command, Insert, args));
        Assert.Equal(42, args.Get<int>("config_server_id"));
    }

    [Fact]
    public void Name_override_wins()
    {
        var call = Insert with { NameOverrides = new Dictionary<DbProvider, string> { [DbProvider.SqlServer] = "[cfg].[uspLegacyInsert]" } };
        Assert.Equal("[cfg].[uspLegacyInsert]", SqlServerProcedureDialect.ProcedureName(call));
    }

    [Theory]
    [InlineData("config_server_id", "@ConfigServerId")]
    [InlineData("search", "@Search")]
    [InlineData("total_count", "@TotalCount")]
    public void Parameter_names_follow_the_generator(string logical, string expected)
        => Assert.Equal(expected, SqlServerProcedureDialect.ParameterName(logical));
}
