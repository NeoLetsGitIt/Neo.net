using System.Text.RegularExpressions;
using Neo.CodeGen.Emit.CSharp;
using Neo.CodeGen.Loading;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>손으로 쓴 SP 연결 (단계 4): .sql 시그니처 읽기(ScriptDom) · XML 과의 대조 · C# 출력.</summary>
public sealed partial class ProcSignatureTests
{
    private const string Config = """
        { "layout": "package", "namespace": "Test", "root": ".", "outputs": { "sqlserverSource": "db" } }
        """;

    private const string GetValueSql = """
        -- 값 조회
        CREATE PROCEDURE [dbo].[uspTestGetValue]
            @ServerType     TINYINT,
            @ConfigPath     NVARCHAR(700),
            @Value          NVARCHAR(MAX)   = NULL OUTPUT,
            @HostName       NVARCHAR(100)   = NULL,
            @Count          INT             = 0 OUTPUT,
            @Debug          BIT             = 0
        AS
        BEGIN
            SET NOCOUNT ON;
            DECLARE @ERROR_SQL_SUCCESS INT = 0, @ERROR_INVALID_PARAM INT = 2, @ERROR_NOT_FOUND INT = 3, @ERROR_LOCKED INT = 4;
            DECLARE @x INT;
            SELECT @x = 1;                                   -- 변수 대입: 결과 아님
            IF @Debug = 1 BEGIN SELECT dbg = 1; RETURN 0; END
            SELECT  e.channel, full_key = @ConfigPath, [value] = @Value FROM dbo.Something AS e;
            RETURN @ERROR_SQL_SUCCESS;
        END
        GO
        """;

    private const string LegacySql = """
        CREATE PROCEDURE dbo.uspLegacyPing
            @Name SYSNAME
        AS
            RETURN 0;
        GO
        """;

    private const string Procs = """
        <Error code="4" kind="Conflict" key="test.locked" />
        <Proc ref="uspTestGetValue" name="GetTestValue" api="GET values" access="public" exclude="Debug">
          <Bind param="ServerType" from="query" />
          <Bind param="ConfigPath" from="query" />
          <Bind param="HostName"   from="query" />
          <Returns codes="3,4" />
        </Proc>
        <Proc ref="uspLegacyPing" name="Ping" api="POST ping/{name}" description="이름 규칙 밖의 SP">
          <Bind param="Name" from="route" />
        </Proc>
        """;

    private static TestModel Model(string body = Procs, string getValueSql = GetValueSql)
    {
        var m = new TestModel(Config).Domain(body);
        Directory.CreateDirectory(Path.Combine(m.Directory, "db", "Test"));
        File.WriteAllText(Path.Combine(m.Directory, "db", "Test", "uspTestGetValue.sql"), getValueSql);
        File.WriteAllText(Path.Combine(m.Directory, "db", "uspLegacyPing.sql"), LegacySql);
        return m;
    }

    // ───────────── 읽기 ─────────────

    [Fact]
    public void Reader_gets_parameters_defaults_outputs_result_sets_and_codes()
    {
        var errors = new List<(string, int, string)>();
        var sp = Assert.Single(SqlServerProcedureReader.Parse("x.sql", GetValueSql, errors));
        Assert.Empty(errors);

        Assert.Equal(("dbo", "uspTestGetValue"), (sp.Schema, sp.Name));
        Assert.Equal(["ServerType", "ConfigPath", "Value", "HostName", "Count", "Debug"], sp.Parameters.Select(p => p.Name));
        Assert.Equal([false, false, true, false, true, false], sp.Parameters.Select(p => p.Output));
        Assert.Equal([false, false, true, true, true, true], sp.Parameters.Select(p => p.HasDefault));
        Assert.Equal(["uint8", "string(700)", "string(max)", "string(100)", "int32", "bool"], sp.Parameters.Select(p => p.Type!.ToString()));

        Assert.Equal(2, sp.ResultSets.Count);   // SELECT @x = … 는 결과가 아니다
        Assert.Equal(["dbg"], sp.ResultSets[0]);
        Assert.Equal(["channel", "full_key", "value"], sp.ResultSets[1]);
        Assert.Equal([0, 2, 3, 4], sp.ReturnCodes.Order());
    }

    [Fact]
    public void Repository_config_model_binds_every_hand_written_procedure()
    {
        var result = Pipeline.Analyze(Path.Combine(ModelTests.FindRepositoryRoot(), "model", "CommonDB", "Config"), allowDrop: false);

        ResultAssert.NoErrors(result);
        Assert.DoesNotContain(result.Diagnostics.Items, x => x.Code == Codes.ProcSignature);
        Assert.Equal(
            ["uspConfigDeleteLocal", "uspConfigGetList", "uspConfigGetValue", "uspConfigImportJson", "uspConfigSetValue"],
            result.Signatures.Keys.Order(StringComparer.Ordinal));
    }

    // ───────────── 대조 ─────────────

    [Fact]
    public void Matching_definition_binds_and_warns_only_about_unread_rows()
    {
        using var m = Model();
        var result = m.Analyze();

        ResultAssert.NoErrors(result);
        Assert.DoesNotContain(result.Diagnostics.Items, x => x.Code == Codes.ProcSignature && x.Message.Contains("Bind"));
        ResultAssert.HasWarning(result, Codes.ProcSignature);   // 결과 행을 돌려주는데 Result 가 없다
        Assert.Equal(2, result.Signatures.Count);
    }

    [Theory]
    [InlineData("""<Bind param="Nope" from="query" />""", "Nope")]                   // SP 에 없는 파라미터
    [InlineData("""<Bind param="Value" from="query" />""", "OUTPUT")]                // OUTPUT 은 받을 수 없다
    [InlineData("""<Bind param="Hostname" from="query" />""", "대소문자")]
    public void Bind_mismatch_is_an_error(string bind, string expected)
    {
        using var m = Model(Procs.Replace("""<Bind param="HostName"   from="query" />""", bind));
        var result = m.Analyze();

        Assert.Contains(result.Diagnostics.Items, x => x.Severity == Severity.Error && x.Code == Codes.ProcSignature && x.Message.Contains(expected));
        Assert.False(result.Signatures.ContainsKey("uspTestGetValue"));
    }

    [Fact]
    public void Required_parameter_without_bind_is_an_error_when_exposed()
    {
        using var m = Model(Procs.Replace("""<Bind param="ConfigPath" from="query" />""", ""));
        var result = m.Analyze();

        Assert.Contains(result.Diagnostics.Items, x => x.Code == Codes.ProcSignature && x.Message.Contains("@ConfigPath"));
    }

    [Fact]
    public void Changed_procedure_is_detected()
    {
        // SP 에서 @ConfigPath 를 지웠다 → XML 의 Bind 가 어긋난다
        using var m = Model(getValueSql: GetValueSql.Replace("    @ConfigPath     NVARCHAR(700),\n", "").Replace("    @ConfigPath     NVARCHAR(700),\r\n", ""));
        var result = m.Analyze();

        Assert.Contains(result.Diagnostics.Items, x => x.Severity == Severity.Error && x.Code == Codes.ProcSignature && x.Message.Contains("ConfigPath"));
    }

    [Fact]
    public void Missing_procedure_and_unparsable_sql_are_errors()
    {
        using var missing = Model(Procs.Replace("uspTestGetValue", "uspTestGone"));
        Assert.Contains(missing.Analyze().Diagnostics.Items, x => x.Code == Codes.ProcSignature && x.Message.Contains("uspTestGone"));

        using var broken = Model(getValueSql: GetValueSql.Replace("AS\n", "AS AS\n").Replace("AS\r\n", "AS AS\r\n"));
        Assert.Contains(broken.Analyze().Diagnostics.Items, x => x.Code == Codes.ProcSignature && x.Message.Contains("파싱"));
    }

    [Fact]
    public void Result_columns_are_checked_against_the_select()
    {
        using var ok = Model(Procs.Replace("<Returns", """<Result many="true"><Column name="channel" type="string(100)" /><Column name="value" type="string(max)" nullable="true" /></Result><Returns"""));
        Assert.DoesNotContain(ok.Analyze().Diagnostics.Items, x => x.Code == Codes.ProcSignature);

        using var bad = Model(Procs.Replace("<Returns", """<Result many="true"><Column name="chanel" type="string(100)" /></Result><Returns"""));
        Assert.Contains(bad.Analyze().Diagnostics.Items, x => x.Severity == Severity.Error && x.Code == Codes.ProcSignature && x.Message.Contains("chanel"));
    }

    [Fact]
    public void Return_codes_missing_from_returns_are_warned()
    {
        using var m = Model(Procs.Replace("""<Returns codes="3,4" />""", """<Returns codes="3" />"""));
        var result = m.Analyze();

        ResultAssert.NoErrors(result);
        Assert.Contains(result.Diagnostics.Items, x => x.Severity == Severity.Warning && x.Code == Codes.ProcSignature && x.Message.Contains("코드 4"));
    }

    [Fact]
    public void Exclude_must_name_an_optional_input()
    {
        using var m = Model(Procs.Replace("exclude=\"Debug\"", "exclude=\"ServerType\""));
        Assert.Contains(m.Analyze().Diagnostics.Items, x => x.Code == Codes.ProcSignature && x.Message.Contains("exclude 'ServerType'"));
    }

    [Fact]
    public void Without_a_source_folder_procs_are_skipped_with_a_warning()
    {
        using var m = new TestModel().Domain(Procs);
        var result = m.Analyze();

        ResultAssert.NoErrors(result);
        ResultAssert.HasWarning(result, Codes.ProcSignature);
        Assert.Empty(result.Signatures);
    }

    // ───────────── C# ─────────────

    private static Dictionary<string, string> Emit(string body = Procs)
    {
        using var m = Model(body);
        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        return new CSharpEmitter(result.Model, "Neo.Test", _ => "Test.entity.xml", result.Signatures).Emit()
            .ToDictionary(f => $"{f.Output}/{f.Path}", f => f.Content.Replace("\r\n", "\n", StringComparison.Ordinal));   // 생성 파일은 CRLF
    }

    [Fact]
    public void Emits_descriptor_method_result_and_endpoint()
    {
        var files = Emit();

        Assert.Equal(
            [
                "contracts/GetTestValueResult.g.cs", "contracts/TestRoutes.g.cs",
                "core/TestDataSource.g.cs", "core/TestGeneratedServices.g.cs", "core/TestProcedures.g.cs", "core/TestStoredProcedures.g.cs",
                "web/TestProcedureApi.g.cs",
            ],
            files.Keys.Order(StringComparer.Ordinal));

        // OUTPUT → 결과 레코드
        Assert.Contains("public sealed record GetTestValueResult(\n    string? Value,\n    int? Count);", files["contracts/GetTestValueResult.g.cs"]);

        // 필수 먼저, 선택은 null 기본값 · exclude 한 @Debug 는 없다
        var procedures = files["core/TestStoredProcedures.g.cs"];
        Assert.Contains("Task<Result<GetTestValueResult>> GetTestValueAsync(byte serverType, string configPath, string? hostName = null, DbTransaction? transaction = null", procedures);
        Assert.Contains("if (hostName is not null) args[\"host_name\"] = hostName;", procedures);
        Assert.DoesNotContain("debug", procedures, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Task<Result> PingAsync(string name,", procedures);
        Assert.Contains("services.TryAddScoped<ITestStoredProcedures, TestStoredProcedures>();", files["core/TestGeneratedServices.g.cs"]);

        // 이름 규칙(usp + 도메인)을 벗어난 SP 는 NameOverrides
        var descriptors = files["core/TestProcedures.g.cs"];
        // 다른 엔진은 ref 의 snake_case (규칙 이름 usp_test_ping 과 다르므로 적는다)
        Assert.Contains("""
                    NameOverrides = new Dictionary<DbProvider, string>
                    {
                        [DbProvider.SqlServer] = "[dbo].[uspLegacyPing]",
                        [DbProvider.PostgreSql] = "usp_legacy_ping",
                        [DbProvider.MySql] = "usp_legacy_ping",
                        [DbProvider.MariaDb] = "usp_legacy_ping",
                    },
            """, descriptors);
        Assert.Contains("using Neo.Data;", descriptors);

        var routes = files["contracts/TestRoutes.g.cs"];
        Assert.Contains("public const string GetTestValue = \"api/test/values\";", routes);
        Assert.Contains("public static string Ping(string name)", routes);
        Assert.Contains("$\"api/test/ping/{Uri.EscapeDataString(name)}\"", routes);

        var api = files["web/TestProcedureApi.g.cs"];
        Assert.Contains("group.MapGet(\"values\", async (byte serverType, string configPath, string? hostName, ITestStoredProcedures procedures", api);
        Assert.Contains(".WithName(\"GetTestValue\").AllowAnonymous()", api);
        Assert.Contains(".ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)", api);
        Assert.Contains("group.MapPost(\"ping/{name}\"", api);
        Assert.Contains(".Produces(StatusCodes.Status204NoContent)", api);
    }

    [Fact]
    public void Body_binds_become_a_validated_request()
    {
        var files = Emit(Procs
            .Replace("api=\"GET values\"", "api=\"PUT values\"")
            .Replace("from=\"query\"", "from=\"body\"")
            .Replace("<Returns", """<Result name="TestRow"><Column name="channel" type="string(100)" /><Column name="value" type="string(max)" nullable="true" /></Result><Returns"""));

        var request = files["contracts/GetTestValueRequest.g.cs"];
        Assert.Contains("[Required(AllowEmptyStrings = true)]\n    [StringLength(700)]\n    public string ConfigPath { get; set; } = string.Empty;", request);
        Assert.Contains("public string? HostName { get; set; }", request);
        Assert.Contains("public sealed record TestRow(\n    string Channel,\n    string? Value);", files["contracts/TestRow.g.cs"]);

        var procedures = files["core/TestStoredProcedures.g.cs"];
        Assert.Contains("Task<Result<TestRow>> GetTestValueAsync(GetTestValueRequest request, CancellationToken cancellationToken = default)", procedures);
        Assert.Contains("new ValidationErrors().AddDataAnnotations(request).ToError()", procedures);
        Assert.Contains("executor.QuerySingleAsync(TestProcedures.GetValue, args, MapTestRow,", procedures);
        Assert.Contains("group.MapPut(\"values\", async (GetTestValueRequest request, ITestStoredProcedures procedures", files["web/TestProcedureApi.g.cs"]);
    }

    [Fact]
    public void Engine_overrides_become_row_outputs_and_names()
    {
        var descriptors = Emit(Procs.Replace("<Returns codes=\"3,4\" />", """
            <Returns codes="3,4" />
            <Engine engine="postgresql" result="row" map="val=Value" />
            <Engine engine="mysql" name="usp_test_value_get" result="row" />
            """))["core/TestProcedures.g.cs"];
        var block = Regex.Match(descriptors, @"/// <summary>uspTestGetValue .*?\};", RegexOptions.Singleline).Value;

        // 규칙 이름(usp_test_get_value)과 같은 엔진은 적지 않는다
        Assert.Contains("""
                    NameOverrides = new Dictionary<DbProvider, string>
                    {
                        [DbProvider.MySql] = "usp_test_value_get",
                    },
            """, block);
        // OUTPUT 논리 이름 → 결과 열 (map 은 열=SQL Server 파라미터), 행이 없으면 NotFound
        Assert.Contains("[DbProvider.PostgreSql] = new Dictionary<string, string> { [\"value\"] = \"val\", [\"count\"] = \"count\" }", block);
        Assert.Contains("[DbProvider.MySql] = new Dictionary<string, string> { [\"value\"] = \"value\", [\"count\"] = \"count\" }", block);
        Assert.DoesNotContain("MariaDb", block);
    }

    [Fact]
    public void Descriptor_parameters_equal_the_procedure_parameters()
    {
        var descriptors = Emit()["core/TestProcedures.g.cs"];
        var block = Regex.Match(descriptors, @"/// <summary>uspTestGetValue .*?Errors,", RegexOptions.Singleline).Value;

        Assert.Equal(["server_type", "config_path", "value", "host_name", "count"], DescriptorParameter().Matches(block).Select(m => m.Groups[1].Value));
        Assert.Contains("new(\"value\", DbType.String, Size: -1, Direction: ProcParamDirection.Output)", block);
    }

    [GeneratedRegex(@"new\(""(\w+)"", DbType")]
    private static partial Regex DescriptorParameter();
}
