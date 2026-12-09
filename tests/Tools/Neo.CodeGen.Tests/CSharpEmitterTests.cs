using System.Text.RegularExpressions;
using Neo.CodeGen.Emit.CSharp;
using Neo.CodeGen.Emit.SqlServer;
using Neo.CodeGen.Model;

namespace Neo.CodeGen.Tests;

/// <summary>C# 출력 (contracts · core · web) 과, SQL 출력과의 일치 (ProcedureCall 파라미터 = SP 파라미터).</summary>
public sealed partial class CSharpEmitterTests
{
    private const string Entities = """
        <Enum name="Color" type="uint8">
          <Value name="Red" value="1" />
          <Value name="Blue" value="2" />
        </Enum>
        <Error code="4" kind="Conflict" key="test.locked" />
        <Entity id="1" name="TestItem" plural="TestItems" description="시험 항목">
          <Field id="1" name="item_id" type="int64" key="true" identity="true" />
          <Field id="2" name="title" type="string(50)" />
          <Field id="3" name="color" type="enum:Color" defaultValue="Blue" />
          <Field id="4" name="memo" type="string(max)" nullable="true" />
          <Field id="5" name="price" type="decimal(10,2)" />
          <Field id="6" name="created" type="datetime(3)" default="now" api="read" />
          <Unique name="UX_TestItem_title" fields="title" lookup="true" />
          <Procedures>
            <Crud ops="Get,List,Insert,Update,Delete" />
            <List search="title,memo" sort="created desc" />
          </Procedures>
          <Api mode="crud" route="items" read="public" write="policy:Test.Write" />
        </Entity>
        """;

    private static (EntityModel Model, Dictionary<string, string> Files) Emit(string body = Entities)
    {
        using var m = new TestModel().Domain(body);
        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        var files = new CSharpEmitter(result.Model, "Neo.Test", _ => "Test.entity.xml").Emit()
            .ToDictionary(f => $"{f.Output}/{f.Path}", f => f.Content);
        return (result.Model, files);
    }

    [Fact]
    public void Emits_contracts_core_and_web_files()
    {
        Assert.Equal(
            [
                "contracts/Color.g.cs", "contracts/SaveTestItemRequest.g.cs", "contracts/TestItemDto.g.cs", "contracts/TestRoutes.g.cs",
                "core/TestDataSource.g.cs", "core/TestGeneratedServices.g.cs", "core/TestItemRepository.g.cs", "core/TestItemService.g.cs", "core/TestProcedures.g.cs",
                "web/TestItemApi.g.cs",
            ],
            Emit().Files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Dto_has_read_fields_and_request_has_write_fields_with_annotations()
    {
        var files = Emit().Files;

        var dto = files["contracts/TestItemDto.g.cs"];
        Assert.Contains("public sealed record TestItemDto(", dto);
        Assert.Contains("long ItemId", dto);
        Assert.Contains("Color Color", dto);
        Assert.Contains("string? Memo", dto);
        Assert.Contains("DateTime Created", dto);

        var request = files["contracts/SaveTestItemRequest.g.cs"];
        Assert.DoesNotContain("ItemId", request);
        Assert.DoesNotContain("Created", request);
        Assert.Contains("[StringLength(50)]", request);
        Assert.Contains("public Color Color { get; set; } = Color.Blue;", request);
        Assert.Contains("[EnumDataType(typeof(Color))]", request);
        Assert.Contains("public decimal Price { get; set; }", request);
        Assert.Contains("public static SaveTestItemRequest From(TestItemDto dto)", request);
    }

    [Fact]
    public void Routes_and_endpoints_follow_the_api_definition()
    {
        var files = Emit().Files;

        var routes = files["contracts/TestRoutes.g.cs"];
        Assert.Contains("public const string TestItems = \"api/test/items\";", routes);
        Assert.Contains("$\"api/test/items/by-title/{Uri.EscapeDataString(title)}\"", routes);

        var api = files["web/TestItemApi.g.cs"];
        Assert.Contains("group.MapGet(\"{itemId:long}\"", api);
        Assert.Contains(".WithName(\"GetTestItems\").AllowAnonymous()", api);
        Assert.Contains(".WithName(\"CreateTestItem\").RequireAuthorization(\"Test.Write\")", api);
        Assert.Contains("ProducesProblem(StatusCodes.Status409Conflict)", api);
    }

    [Fact]
    public void Domain_errors_and_service_hooks_are_generated()
    {
        var files = Emit().Files;

        Assert.Contains("[4] = new(ErrorType.Conflict, \"test.locked\"),", files["core/TestProcedures.g.cs"]);

        var service = files["core/TestItemService.g.cs"];
        Assert.Contains("partial void OnValidate(SaveTestItemRequest request, ValidationErrors errors);", service);
        Assert.Contains("partial void OnDeleting(long itemId, ref Error? veto);", service);
    }

    [Fact]
    public void Read_only_api_maps_no_write_endpoints()
    {
        var files = Emit(Entities.Replace("mode=\"crud\"", "mode=\"readonly\"")).Files;

        var api = files["web/TestItemApi.g.cs"];
        Assert.Contains("GetTestItem", api);
        Assert.DoesNotContain("MapPost", api);
        Assert.DoesNotContain("MapDelete", api);
    }

    [Fact]
    public void Procedure_descriptors_match_the_generated_sql_parameters()
        => AssertDescriptorsMatchSql(Emit());

    [Fact]
    public void Repository_config_model_descriptors_match_the_generated_sql_parameters()
    {
        var result = Pipeline.Analyze(Path.Combine(ModelTests.FindRepositoryRoot(), "model", "CommonDB", "Config"), allowDrop: false);
        ResultAssert.NoErrors(result);
        var files = new CSharpEmitter(result.Model, "Neo.Config", _ => "x").Emit().ToDictionary(f => $"{f.Output}/{f.Path}", f => f.Content);
        AssertDescriptorsMatchSql((result.Model, files));
    }

    private static void AssertDescriptorsMatchSql((EntityModel Model, Dictionary<string, string> Files) emitted)
    {
        var sql = new SqlServerEmitter(emitted.Model, _ => "x").Emit().Where(f => f.Path.StartsWith("usp", StringComparison.Ordinal)).ToList();
        Assert.NotEmpty(sql);
        var procedures = string.Concat(emitted.Files.Where(f => f.Key.EndsWith("Procedures.g.cs", StringComparison.Ordinal)).Select(f => f.Value));

        foreach (var file in sql)
        {
            var procedure = file.Path[..^".g.sql".Length];
            var sqlParams = SqlParameter().Matches(file.Content.Split("AS\r\nBEGIN")[0]).Select(m => m.Groups[1].Value).ToList();

            var descriptor = Regex.Match(procedures, $@"/// <summary>{procedure}</summary>.*?Errors,", RegexOptions.Singleline);
            Assert.True(descriptor.Success, $"{procedure} 기술자가 없습니다.");
            var csParams = DescriptorParameter().Matches(descriptor.Value).Select(m => Naming.ToPascal(m.Groups[1].Value)).ToList();

            Assert.NotEmpty(sqlParams);
            Assert.Equal(sqlParams, csParams);
        }
    }

    [GeneratedRegex(@"^\t@(\w+)\t", RegexOptions.Multiline)]
    private static partial Regex SqlParameter();

    [GeneratedRegex(@"new\(""(\w+)"", DbType")]
    private static partial Regex DescriptorParameter();
}
