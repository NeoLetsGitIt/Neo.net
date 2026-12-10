using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>모델 읽기 · XSD · 의미 검사 (docs/ENTITY_CODEGEN.md 단계 1).</summary>
public sealed class ModelTests
{
    private const string Server = """
        <Entity id="1" name="TestServer" plural="TestServers">
          <Field id="1" name="test_server_id" type="int32" key="true" identity="true" />
          <Field id="2" name="host_name" type="string(100)" />
          <Field id="3" name="created" type="datetime(0)" default="now" api="read" />
          <Unique name="UX_TestServer_host_name" fields="host_name" lookup="true" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
            <List search="host_name" sort="created desc" />
          </Procedures>
          <Api mode="crud" route="servers" />
        </Entity>
        """;

    [Fact]
    public void Repository_config_model_is_valid()
    {
        var root = FindRepositoryRoot();
        var result = Pipeline.Analyze(Path.Combine(root, "model", "CommonDB", "Config"), allowDrop: false);

        ResultAssert.NoErrors(result);
        Assert.DoesNotContain(result.Diagnostics.Items, x => x.Severity == Severity.Warning);
        Assert.Equal(["ConfigServer", "ConfigKeyValue", "LogConfigRequest"], result.Model.Entities.Select(e => e.Name));
        Assert.Empty(result.Changes);   // model.lock.json 과 일치 (커밋된 잠금 파일이 최신)
    }

    [Fact]
    public void Valid_model_loads_with_defaults_applied()
    {
        using var m = new TestModel().Domain(Server);
        var result = m.Analyze();

        ResultAssert.NoErrors(result);
        var domain = Assert.Single(result.Model.Domains);
        Assert.Equal("dbo", domain.Schema);
        var entity = Assert.Single(domain.Entities);
        Assert.Equal(ApiAccess.Read, entity.FindField("test_server_id")!.Api);       // identity → read
        Assert.Equal(ApiAccess.ReadWrite, entity.FindField("host_name")!.Api);       // 기본 → read,write
        Assert.Equal(AccessRule.Authenticated, entity.Api!.Read);                    // 기본: 로그인 필요
        Assert.Equal(
            ["GetTestServers", "GetTestServer", "GetTestServerByHostName", "CreateTestServer", "UpdateTestServer", "DeleteTestServer"],
            Naming.OperationIds(entity));
    }

    [Fact]
    public void Malformed_xml_is_reported_with_line()
    {
        using var m = new TestModel().Raw("<Model xmlns=\"urn:neo:entity:1\">\n<Domain name=\"A\" errorPrefix=\"AA\">\n</Model>");
        var result = m.Analyze();

        ResultAssert.HasError(result, Codes.XmlMalformed);
        Assert.True(result.Diagnostics.Items.First(x => x.Code == Codes.XmlMalformed).Location.Line > 0);
    }

    [Fact]
    public void Xsd_violation_stops_before_semantic_checks()
    {
        using var m = new TestModel().Domain("""
            <Entity name="NoId">
              <Field id="1" name="BadName" type="int32" key="true" />
            </Entity>
            """);
        var result = m.Analyze();

        ResultAssert.HasError(result, Codes.XsdViolation);
        Assert.Empty(result.Model.Domains);
    }

    [Fact]
    public void Missing_model_files_and_config_are_errors()
    {
        using var m = new TestModel(config: null);
        var result = m.Analyze();

        ResultAssert.HasError(result, Codes.NoModelFiles);
        ResultAssert.HasError(result, Codes.ConfigInvalid);
    }

    [Fact]
    public void Invalid_config_layout_and_output_are_errors()
    {
        using var m = new TestModel("""{ "layout": "x", "namespace": "T", "outputs": { "nope": "a" } }""").Domain(Server);
        var result = m.Analyze();

        Assert.Equal(2, result.Diagnostics.Items.Count(x => x.Code == Codes.ConfigInvalid));
    }

    [Theory]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Field id="2" name="a" type="int32" />""", Codes.DuplicateName)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Field id="1" name="b" type="int32" />""", Codes.DuplicateId)]
    [InlineData("""<Field id="1" name="a" type="string(5000)" key="true" />""", Codes.InvalidType)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Field id="2" name="b" type="enum:Missing" />""", Codes.UnknownEnum)]
    [InlineData("""<Field id="1" name="a" type="int32" />""", Codes.KeyRule)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" nullable="true" />""", Codes.KeyRule)]
    [InlineData("""<Field id="1" name="a" type="string(10)" key="true" identity="true" />""", Codes.IdentityRule)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Field id="2" name="b" type="int32" defaultValue="1"><Computed>{a} + 1</Computed></Field>""", Codes.ComputedRule)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Field id="2" name="b" type="int32"><Computed>{zzz} + 1</Computed></Field>""", Codes.UnknownField)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Field id="2" name="b" type="int32"><Computed>{b} + 1</Computed></Field>""", Codes.ComputedRule)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Field id="2" name="b" type="int32" default="now" />""", Codes.DefaultRule)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Field id="2" name="b" type="uint8" defaultValue="300" />""", Codes.DefaultRule)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Field id="2" name="b" type="int32" collation="binary" />""", Codes.CollationRule)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" identity="true" api="read,write" />""", Codes.ApiRule)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Unique name="UX_A" fields="a,zzz" />""", Codes.UnknownField)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Index name="IX_A" fields="a" include="a" />""", Codes.UnknownField)]
    [InlineData("""<Field id="1" name="a" type="int32" key="true" /><Field id="2" name="a_b" type="int32" csName="A" />""", Codes.DuplicateName)]
    public void Entity_rule_violations_are_reported(string fields, string expectedCode)
    {
        using var m = new TestModel().Domain($"""<Entity id="1" name="Thing">{fields}</Entity>""");
        ResultAssert.HasError(m.Analyze(), expectedCode);
    }

    [Fact]
    public void Api_requires_plural_route_crud_and_routable_keys()
    {
        using var m = new TestModel().Domain("""
            <Entity id="1" name="Pair">
              <Field id="1" name="a" type="int32" key="true" />
              <Field id="2" name="b" type="date" key="true" />
              <Procedures><Crud ops="List" /></Procedures>
              <Api mode="readonly" />
            </Entity>
            """);
        var result = m.Analyze();

        Assert.Contains(result.Diagnostics.Items, x => x.Code == Codes.ApiRule && x.Message.Contains("plural"));
        Assert.Contains(result.Diagnostics.Items, x => x.Code == Codes.ApiRule && x.Message.Contains("route"));
        ResultAssert.HasError(result, Codes.KeyRule);
    }

    [Fact]
    public void Operation_id_collision_between_entity_and_proc_is_reported()
    {
        using var m = new TestModel().Domain(Server + """
            <Proc ref="uspTestAnything" name="GetTestServers" api="GET anything" />
            """);
        ResultAssert.HasError(m.Analyze(), Codes.DuplicateOperationId);
    }

    [Fact]
    public void Proc_name_colliding_with_generated_crud_procedure_is_reported()
    {
        using var m = new TestModel().Domain(Server + """<Proc ref="uspTestGetServer" />""");
        ResultAssert.HasError(m.Analyze(), Codes.DuplicateDbObject);
    }

    [Theory]
    [InlineData("""<Error code="3" kind="NotFound" key="test.not_found" />""")]
    [InlineData("""<Error code="1000" kind="Conflict" key="test.big" />""")]
    [InlineData("""<Error code="4" kind="Conflict" key="Bad Key" />""")]
    [InlineData("""<Error code="4" kind="Conflict" key="test.a" /><Error code="4" kind="Conflict" key="test.b" />""")]
    [InlineData("""<Proc ref="uspTestX"><Returns codes="9" /></Proc>""")]
    public void Error_code_rules(string body)
    {
        using var m = new TestModel().Domain(body);
        ResultAssert.HasError(m.Analyze(), Codes.ErrorCodeRule);
    }

    [Fact]
    public void Proc_route_binds_must_match_path_placeholders()
    {
        using var m = new TestModel().Domain("""
            <Proc ref="uspTestX" name="GetX" api="GET x/{configPath}">
              <Bind param="Other" from="route" />
            </Proc>
            """);
        var result = m.Analyze();

        Assert.Equal(2, result.Diagnostics.Items.Count(x => x.Code == Codes.ProcRule));
    }

    [Fact]
    public void Enum_rules()
    {
        using var m = new TestModel().Domain("""
            <Enum name="Bad" type="uint8"><Value name="A" value="1" /><Value name="B" value="1" /><Value name="C" value="256" /></Enum>
            <Enum name="Str" type="string(10)"><Value name="A" value="1" /></Enum>
            """);
        var result = m.Analyze();

        Assert.Equal(3, result.Diagnostics.Items.Count(x => x.Code == Codes.EnumRule && x.Severity == Severity.Error));
    }

    [Fact]
    public void Same_domain_in_two_files_is_merged_and_must_agree()
    {
        using var ok = new TestModel()
            .Domain(Server, file: "A.entity.xml")
            .Domain("""<Error code="4" kind="Conflict" key="test.x" />""", file: "B.entity.xml");
        var merged = ok.Analyze();
        ResultAssert.NoErrors(merged);
        Assert.Single(merged.Model.Domains);
        Assert.Single(merged.Model.Domains[0].Errors);

        using var bad = new TestModel()
            .Domain(Server, file: "A.entity.xml")
            .Domain("", prefix: "ZZ", file: "B.entity.xml");
        ResultAssert.HasError(bad.Analyze(), Codes.DomainMismatch);
    }

    [Theory]
    [InlineData("int32", TypeKind.Int32, null)]
    [InlineData("string(100)", TypeKind.String, 100)]
    [InlineData("string(max)", TypeKind.String, LogicalType.Max)]
    [InlineData("sysname", TypeKind.SysName, 128)]
    [InlineData("binary(16)", TypeKind.Binary, 16)]
    public void Logical_types_parse(string text, TypeKind kind, int? length)
    {
        var type = LogicalType.TryParse(text, out var error);
        Assert.Null(error);
        Assert.Equal(kind, type!.Kind);
        Assert.Equal(length, type.Length);
        Assert.Equal(text, type.ToString());
    }

    [Theory]
    [InlineData("decimal(18,2)")]
    [InlineData("datetime(3)")]
    [InlineData("enum:ServerType")]
    public void Logical_type_round_trips(string text) => Assert.Equal(text, LogicalType.TryParse(text, out _)!.ToString());

    [Theory]
    [InlineData("string")]
    [InlineData("string(0)")]
    [InlineData("decimal(10,11)")]
    [InlineData("datetime(8)")]
    [InlineData("int32(4)")]
    [InlineData("varchar(10)")]
    public void Invalid_logical_types_fail(string text)
    {
        Assert.Null(LogicalType.TryParse(text, out var error));
        Assert.NotNull(error);
    }

    [Theory]
    [InlineData("host_name", "HostName", "hostName")]
    [InlineData("config_server_id", "ConfigServerId", "configServerId")]
    [InlineData("key", "Key", "key")]
    public void Snake_to_pascal_and_camel(string snake, string pascal, string camel)
    {
        Assert.Equal(pascal, Naming.ToPascal(snake));
        Assert.Equal(camel, Naming.ToCamel(snake));
    }

    [Theory]
    [InlineData("ConfigServer", "config_server")]
    [InlineData("LogConfigRequest", "log_config_request")]
    [InlineData("HTTPRequest", "http_request")]
    public void Pascal_to_snake(string pascal, string snake) => Assert.Equal(snake, Naming.ToSnake(pascal));

    [Theory]
    [InlineData("Config", "ConfigServer", "Server")]
    [InlineData("Config", "LogConfigRequest", "LogConfigRequest")]
    [InlineData("Config", "Configuration", "Configuration")]
    public void Noun_strips_domain_prefix(string domain, string entity, string noun) => Assert.Equal(noun, Naming.Noun(domain, entity));

    internal static string FindRepositoryRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Neo.net.sln"))) return dir.FullName;
        }
        throw new InvalidOperationException("저장소 루트(Neo.net.sln)를 찾을 수 없습니다.");
    }
}
