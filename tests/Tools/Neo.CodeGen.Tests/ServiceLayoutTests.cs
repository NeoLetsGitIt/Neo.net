using Neo.CodeGen.Emit;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>layout=service (docs/ENTITY_CODEGEN.md §11.4): 4계층 출력 위치 · 네임스페이스 · 인터페이스/구현 분리 · 설정 검사.</summary>
public sealed class ServiceLayoutTests
{
    private const string Config = """
        { "layout": "service", "namespace": "Neo.Test", "root": ".",
          "outputs": {
            "contracts": "Contracts/Generated", "application": "Application/Generated",
            "infrastructure": "Infrastructure/Generated", "web": "Web/Generated",
            "sqlserverSource": "db" } }
        """;

    private const string Body = """
        <Entity id="1" name="TestItem" plural="TestItems">
          <Field id="1" name="item_id" type="int32" key="true" identity="true" />
          <Field id="2" name="title" type="string(50)" />
          <Procedures><Crud ops="Get,List,Insert,Update,Delete" /></Procedures>
          <Api mode="crud" route="items" />
        </Entity>
        <Proc ref="uspTestPing" name="Ping" api="POST ping/{name}"><Bind param="Name" from="route" /></Proc>
        """;

    private const string PingSql = """
        CREATE PROCEDURE dbo.uspTestPing
            @Name NVARCHAR(50)
        AS
            RETURN 0;
        GO
        """;

    private static Dictionary<string, string> Generate()
    {
        using var m = new TestModel(Config).Domain(Body);
        Directory.CreateDirectory(Path.Combine(m.Directory, "db"));
        File.WriteAllText(Path.Combine(m.Directory, "db", "uspTestPing.sql"), PingSql);

        var result = m.Analyze();
        ResultAssert.NoErrors(result);
        var d = new DiagnosticBag();
        new Generator(result).Run(check: false, d);
        Assert.False(d.HasErrors, string.Join(Environment.NewLine, d.Items));

        return Directory.GetFiles(m.Directory, "*.g.cs", SearchOption.AllDirectories)
            .ToDictionary(
                p => Path.GetRelativePath(m.Directory, p).Replace('\\', '/'),
                p => File.ReadAllText(p).Replace("\r\n", "\n", StringComparison.Ordinal));
    }

    [Fact]
    public void Files_go_to_the_four_layers()
    {
        var files = Generate();

        Assert.Equal(
            [
                "Application/Generated/ITestItemRepository.g.cs",
                "Application/Generated/ITestStoredProcedures.g.cs",
                "Application/Generated/TestGeneratedServices.g.cs",
                "Application/Generated/TestItemService.g.cs",
                "Contracts/Generated/SaveTestItemRequest.g.cs",
                "Contracts/Generated/TestItemDto.g.cs",
                "Contracts/Generated/TestRoutes.g.cs",
                "Infrastructure/Generated/TestDataSource.g.cs",
                "Infrastructure/Generated/TestGeneratedServices.g.cs",
                "Infrastructure/Generated/TestItemRepository.g.cs",
                "Infrastructure/Generated/TestProcedures.g.cs",
                "Infrastructure/Generated/TestStoredProcedures.g.cs",
                "Web/Generated/TestItemApi.g.cs",
                "Web/Generated/TestProcedureApi.g.cs",
            ],
            files.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Interfaces_live_in_application_and_implementations_in_infrastructure()
    {
        var files = Generate();

        var repoContract = files["Application/Generated/ITestItemRepository.g.cs"];
        Assert.Contains("namespace Neo.Test.Application;", repoContract);
        Assert.Contains("public interface ITestItemRepository", repoContract);
        Assert.DoesNotContain("Neo.Test.Infrastructure", repoContract);   // 안쪽 계층은 바깥을 모른다

        var repo = files["Infrastructure/Generated/TestItemRepository.g.cs"];
        Assert.Contains("namespace Neo.Test.Infrastructure;", repo);
        Assert.Contains("using Neo.Test.Application;", repo);
        Assert.Contains("ITestItemRepository", repo);
        Assert.DoesNotContain("public interface", repo);

        Assert.Contains("public interface ITestStoredProcedures", files["Application/Generated/ITestStoredProcedures.g.cs"]);
        Assert.Contains("namespace Neo.Test.Infrastructure;", files["Infrastructure/Generated/TestStoredProcedures.g.cs"]);

        Assert.Contains("namespace Neo.Test.Application;", files["Application/Generated/TestItemService.g.cs"]);
        foreach (var name in new[] { "TestProcedures", "TestDataSource" })
            Assert.Contains("namespace Neo.Test.Infrastructure;", files[$"Infrastructure/Generated/{name}.g.cs"]);

        var api = files["Web/Generated/TestItemApi.g.cs"];
        Assert.Contains("using Neo.Test.Application;", api);
        Assert.Contains("using Neo.Test.Application;", files["Web/Generated/TestProcedureApi.g.cs"]);
    }

    [Fact]
    public void Each_layer_registers_its_own_services()
    {
        var files = Generate();

        var app = files["Application/Generated/TestGeneratedServices.g.cs"];
        Assert.Contains("AddTestGeneratedApplication", app);
        Assert.Contains("TestItemService", app);
        Assert.DoesNotContain("TestItemRepository>", app.Replace("ITestItemRepository>", "", StringComparison.Ordinal));   // 구현 등록은 Infrastructure

        var infra = files["Infrastructure/Generated/TestGeneratedServices.g.cs"];
        Assert.Contains("AddTestGeneratedInfrastructure", infra);
        Assert.Contains("ITestItemRepository, TestItemRepository", infra);
        Assert.Contains("ITestStoredProcedures, TestStoredProcedures", infra);
    }

    [Theory]
    [InlineData("package", "application")]
    [InlineData("package", "infrastructure")]
    [InlineData("service", "core")]
    public void Outputs_must_match_the_layout(string layout, string output)
    {
        using var m = new TestModel($$"""
            { "layout": "{{layout}}", "namespace": "Neo.Test", "root": ".", "outputs": { "{{output}}": "x" } }
            """).Domain(Body.Split("<Proc ")[0]);

        var result = m.Analyze();
        ResultAssert.HasError(result, Codes.ConfigInvalid);
        Assert.Contains(result.Diagnostics.Items, x => x.Code == Codes.ConfigInvalid && x.Message.Contains($"'{output}'", StringComparison.Ordinal));
    }
}
